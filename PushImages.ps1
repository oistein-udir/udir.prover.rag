$repoRoot = (Get-Location).Path
$dockerfileApi = (Resolve-Path "./src/Udir.Chatbot.Api/Dockerfile").Path
$dockerfileIngestion = (Resolve-Path "./src/Udir.Chatbot.Ingestion/Dockerfile").Path
$imageTagApi = "1.0.1"
$imageTagIngestion = "1.0.0"

Write-Host "*************************************************" -ForegroundColor Green
Write-Host "Building API" -ForegroundColor Green
Write-Host "*************************************************" -ForegroundColor Green
az acr build `
  --registry chatbotdev7b86cefcacr `
  --resource-group rg-chatbot-dev `
  --image "udir-chatbot-api:$imageTagApi" `
  --file "$dockerfileApi" `
  --no-logs `
  --output none `
  "$repoRoot"

if ($LASTEXITCODE -ne 0) {
    throw "API build failed; deployment stopped."
}

Write-Host "*************************************************" -ForegroundColor Green
Write-Host "Pushing API" -ForegroundColor Green
Write-Host "*************************************************" -ForegroundColor Green
az containerapp update `
  --resource-group rg-chatbot-dev `
  --name chatbot-dev-api `
  --image "chatbotdev7b86cefcacr.azurecr.io/udir-chatbot-api:$imageTagApi" `
  --output none

if ($LASTEXITCODE -ne 0) {
    throw "API deployment failed."
}

Write-Host "*************************************************" -ForegroundColor Green
Write-Host "Building Ingestion" -ForegroundColor Green
Write-Host "*************************************************" -ForegroundColor Green
az acr build `
  --registry chatbotdev7b86cefcacr `
  --resource-group rg-chatbot-dev `
  --image "udir-chatbot-ingestion:$imageTagIngestion" `
  --file "$dockerfileIngestion" `
  --no-logs `
  --output none `
  "$repoRoot"

if ($LASTEXITCODE -ne 0) {
    throw "Ingestion build failed; deployment stopped."
}

Write-Host "*************************************************" -ForegroundColor Green
Write-Host "Pushing Ingestion" -ForegroundColor Green
Write-Host "*************************************************" -ForegroundColor Green
az containerapp update `
  --resource-group rg-chatbot-dev `
  --name chatbot-dev-ingestion `
  --image "chatbotdev7b86cefcacr.azurecr.io/udir-chatbot-ingestion:$imageTagIngestion" `
  --output none

if ($LASTEXITCODE -ne 0) {
    throw "Ingestion deployment failed."
}
