Write-Host "*************************************************" -ForegroundColor Green
Write-Host "Downloading" -ForegroundColor Green
Write-Host "*************************************************" -ForegroundColor Green
az containerapp exec `
  --resource-group rg-chatbot-dev `
  --name chatbot-dev-ollama `
  --command "ollama pull bge-m3"

Write-Host "*************************************************" -ForegroundColor Green
Write-Host "Downloading" -ForegroundColor Green
Write-Host "*************************************************" -ForegroundColor Green
az containerapp exec `
  --resource-group rg-chatbot-dev `
  --name chatbot-dev-ollama `
  --command "ollama pull llama3.1:8b"

Write-Host "*************************************************" -ForegroundColor Green
Write-Host "Validating" -ForegroundColor Green
Write-Host "*************************************************" -ForegroundColor Green
az containerapp exec `
  --resource-group rg-chatbot-dev `
  --name chatbot-dev-ollama `
  --command "ollama list"
