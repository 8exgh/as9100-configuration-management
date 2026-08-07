using System.Threading.RateLimiting;
using AS9100.Api.Auth;
using AS9100.Api.EventStore;
using AS9100.Api.Processors;
using AS9100.Api.ReadModel;
using AS9100.Api.Slices.ApproveRevision;
using AS9100.Api.Slices.AttachRevisionDocument;
using AS9100.Api.Slices.CreateRevision;
using AS9100.Api.Slices.DownloadAttachment;
using AS9100.Api.Slices.GetItemDetail;
using AS9100.Api.Slices.GetItemsWithSupersededApprovedRevision;
using AS9100.Api.Slices.GetPendingMyApproval;
using AS9100.Api.Slices.GetRegister;
using AS9100.Api.Slices.ObsoleteRevision;
using AS9100.Api.Slices.RegisterControlledItem;
using AS9100.Api.Slices.RejectRevision;
using AS9100.Api.Slices.SubmitRevisionForReview;
using AS9100.Api.Tenancy;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;

var builder = WebApplication.CreateBuilder(args);

// All state lives under one directory: master.db (tenants + accounts) beside tenants/<id>.db
// (one event database per tenant). In the container this is a bind mount; locally it is ./data.
var dataDirectory = Path.GetFullPath(builder.Configuration["Storage:DataDirectory"] ?? "data");
Directory.CreateDirectory(dataDirectory);

var tenantStores = new TenantStores(dataDirectory);
builder.Services.AddSingleton(tenantStores);
builder.Services.AddSingleton(new MasterDb(tenantStores.MasterDbPath));

// The slices inject SqliteEventStore / ReadModelStore / CommandExecutor directly and stay
// tenant-unaware: these scoped factories hand each authenticated request its own tenant's
// stack, resolved from the token's tenant claim.
builder.Services.AddScoped(provider => TenantStackFor(provider).Store);
builder.Services.AddScoped(provider => TenantStackFor(provider).ReadModel);
builder.Services.AddScoped(provider => TenantStackFor(provider).Executor);

static TenantStack TenantStackFor(IServiceProvider provider)
{
    var context = provider.GetRequiredService<IHttpContextAccessor>().HttpContext
        ?? throw new InvalidOperationException("Tenant-scoped services require an HTTP request.");
    var tenantId = JwtTokens.RequiredTenantId(context.User);
    return provider.GetRequiredService<TenantStores>().StackFor(tenantId);
}

// Registered as a singleton as well as a hosted service so tests can tick it deterministically
// instead of sleeping through the 1s timer.
builder.Services.AddSingleton<AutoObsoleteProcessor>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<AutoObsoleteProcessor>());

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpContextCurrentUser>();

builder.Services.AddAppJwtAuthentication(builder.Configuration, builder.Environment);
builder.Services.AddOpenApi();

// Sign-in and sign-up are the only endpoints an outsider can hit, so they get a per-IP budget
// that is irrelevant to a person and hostile to a credential stuffer. The client IP comes from
// X-Forwarded-For via the nginx tier (UseForwardedHeaders below).
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(AuthEndpoints.RateLimitPolicy, context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                // Overridable so the integration tests, which sign in dozens of times a minute
                // from one address, don't trip it.
                PermitLimit = builder.Configuration.GetValue("Auth:RateLimitPerMinute", 20),
                Window = TimeSpan.FromMinutes(1),
            }));
});

// Attachments are capped in the handler so we can return the spec's 413; keep the transport limit
// above that so an oversized upload reaches our check instead of being cut off by Kestrel.
builder.Services.Configure<FormOptions>(options =>
{
    options.MultipartBodyLengthLimit = AttachRevisionDocumentHandler.MaxAttachmentBytes + (1024 * 1024);
});

builder.Services.AddCors(options => options.AddDefaultPolicy(policy => policy
    .WithOrigins("http://localhost:5173")
    .AllowAnyHeader()
    .AllowAnyMethod()));

var app = builder.Build();

await app.Services.GetRequiredService<MasterDb>().InitializeAsync();

// The API is only reachable through the nginx tier (its port is never published), so its
// X-Forwarded-For is trustworthy; the default loopback-only proxy filter would ignore it and
// collapse every caller into one rate-limit bucket.
var forwardedOptions = new ForwardedHeadersOptions { ForwardedHeaders = ForwardedHeaders.XForwardedFor };
forwardedOptions.KnownNetworks.Clear();
forwardedOptions.KnownProxies.Clear();
app.UseForwardedHeaders(forwardedOptions);

app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// Accounts and sessions
app.MapAuthEndpoints();
app.MapAdminEndpoints();
app.MapOrganizationEndpoints();

// Commands (spec §7)
app.MapRegisterControlledItem();
app.MapCreateRevision();
app.MapSubmitRevisionForReview();
app.MapApproveRevision();
app.MapRejectRevision();
app.MapObsoleteRevision();
app.MapAttachRevisionDocument();

// Queries (spec §9)
app.MapGetRegister();
app.MapGetItemDetail();
app.MapGetPendingMyApproval();
app.MapGetItemsWithSupersededApprovedRevision();
app.MapDownloadAttachment();

app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();

app.Run();

/// <summary>Exposed so the integration tests can host the app with <c>WebApplicationFactory</c>.</summary>
public partial class Program;
