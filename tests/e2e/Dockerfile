# Image version must match the @playwright/test version in package.json, so the browsers
# baked into the image are exactly the ones the installed test runner expects.
FROM mcr.microsoft.com/playwright:v1.62.1-noble
WORKDIR /e2e
COPY package.json package-lock.json ./
RUN npm ci
COPY . .
ENV CI=1
CMD ["npx", "playwright", "test", "--project=e2e"]
