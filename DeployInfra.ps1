#./infra/Provision-Azure.ps1 `
#    -SubscriptionId "8ccbc78b-bdfd-4429-b1aa-19d5a6a1e3e5" `
#    -ResourceGroup "rg-chatbot-dev" `
#    -NamePrefix "chatbot-dev" `
#    -Location "swedencentral"

./infra/Provision-Azure.ps1 `
  -SubscriptionId "8ccbc78b-bdfd-4429-b1aa-19d5a6a1e3e5" `
  -ResourceGroup "rg-chatbot-dev" `
  -NamePrefix "chatbot-dev" `
  -Location "swedencentral" `
  -EnableGpu `
  -UseLocalSqlite
