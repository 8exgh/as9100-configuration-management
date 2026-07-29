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
using Microsoft.AspNetCore.Http.Features;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("EventStore")
    ?? "Host=localhost;Port=5432;Database=as9100;Username=postgres;Password=postgres";

builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
builder.Services.AddSingleton<PostgresEventStore>();
builder.Services.AddSingleton<CommandExecutor>();

// The read model is in-memory and shared process-wide: a singleton all queries project over
// (spec §2.3). It is rebuilt from the event stream on every start; nothing about it is persisted.
builder.Services.AddSingleton<ReadModelStore>();

// Registered as a singleton as well as a hosted service so tests can tick it deterministically
// instead of sleeping through the 1s timer.
builder.Services.AddSingleton<AutoObsoleteProcessor>();
builder.Services.AddHostedService(provider => provider.GetRequiredService<AutoObsoleteProcessor>());

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentUser, HttpContextCurrentUser>();

builder.Services.AddDevJwtAuthentication(builder.Configuration);
builder.Services.AddOpenApi();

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

await SchemaInitializer.InitializeAsync(app.Services.GetRequiredService<NpgsqlDataSource>());

app.UseCors();
app.UseAuthentication();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapDevTokenEndpoint(builder.Configuration);
}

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
