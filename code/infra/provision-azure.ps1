<#
.SYNOPSIS
    Creates the Azure resources the demos need and writes their (git-ignored) settings files.

.DESCRIPTION
    Everything lives in ONE resource group, so cleaning up is a single command:
        az group delete --subscription <subscription-id> --name <resource-group> --yes

    Resources
      * Microsoft Foundry resource (Cognitive Services kind AIServices, S0) with a Foundry project:
        a chat deployment, an optional second chat deployment (the "compare" scenario) and an
        embeddings deployment. The demos call the models through the resource's Azure OpenAI
        endpoint (https://<name>.openai.azure.com/), so no code change is needed.
      * Azure AI Search, Free tier (Evaluation demo: Kernel Memory vector store).
      * Log Analytics workspace with a daily cap + workspace-based Application Insights
        (Monitoring and Telemetry demos), connected to the Foundry project for tracing.

    Settings files written (all git-ignored)
      Telemetry\.env
      Monitoring\hostsettings.json
      Evaluation\Abyx.AI.EvaluationTests\testsettings.json
      AgentEvalDemo\.env

    Sign in first (az login) with the account that owns the subscription and pass the subscription id
    explicitly, so nothing is ever created in a subscription you did not choose. Model versions and
    free quota are discovered from the region, so the script keeps working when the catalog changes.

.EXAMPLE
    az login
    .\provision-azure.ps1 -SubscriptionId 00000000-0000-0000-0000-000000000000
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $SubscriptionId,
    [string] $Location = 'swedencentral',
    [Alias('OpenAiLocation')] [string] $FoundryLocation = 'swedencentral',
    [Alias('OpenAiName')] [string] $FoundryName,
    [string] $ProjectName = 'netcoreconf-demos',
    [string] $SearchLocation = 'westeurope',
    [string] $ResourceGroup = 'rg-netcoreconf2026-demos',
    [string] $Prefix = 'ncc2026',
    [string] $ChatModel = 'gpt-4.1-mini',
    [string] $SecondChatModel = 'gpt-4.1-nano',
    [string] $EmbeddingModel = 'text-embedding-3-small',
    [int] $ChatCapacity = 50,
    [int] $EmbeddingCapacity = 50,
    [switch] $SkipSearch,
    [switch] $Yes
)

$ErrorActionPreference = 'Stop'
$env:AZURE_CORE_COLLECT_TELEMETRY = 'false'
$env:AZURE_EXTENSION_USE_DYNAMIC_INSTALL = 'yes_without_prompt'

$codeRoot = Split-Path -Parent $PSScriptRoot

function Write-Step([string] $Text) { Write-Host "`n== $Text" -ForegroundColor Cyan }
function Write-Detail([string] $Text) { Write-Host "   $Text" }

# Runs the Azure CLI and stops the script on a non-zero exit code. Returns what the command printed.
function Invoke-Az {
    $output = & az @args --only-show-errors
    if ($LASTEXITCODE -ne 0) { throw "az $($args -join ' ') failed with exit code $LASTEXITCODE." }
    $output
}

function Invoke-AzJson {
    $text = (Invoke-Az @args -o json) -join "`n"
    if ([string]::IsNullOrWhiteSpace($text)) { return $null }
    # Windows PowerShell 5.1 otherwise emits a JSON array as a single pipeline object.
    $parsed = $text | ConvertFrom-Json
    $parsed
}

function Write-TextFile([string] $Path, [string] $Content) {
    & git -C $codeRoot check-ignore --quiet -- $Path
    if ($LASTEXITCODE -ne 0) { throw "Refusing to write credentials to a path that is not git-ignored: $Path" }
    [IO.File]::WriteAllText($Path, $Content, (New-Object Text.UTF8Encoding($false)))
    Write-Detail ('wrote ' + $Path.Substring($codeRoot.Length + 1))
}

Write-Step 'Checking the Azure CLI sign-in'
$account = Invoke-AzJson account show --subscription $SubscriptionId
Write-Detail "Account:      $($account.user.name)"
Write-Detail "Subscription: $($account.name) ($($account.id))"
Write-Detail "Tenant:       $($account.tenantId)"
Write-Detail "Location:     $Location, resource group: $ResourceGroup"
Write-Detail "Foundry region: $FoundryLocation, Search region: $SearchLocation"
if (-not $Yes) {
    if ((Read-Host 'Create the resources in this subscription? (y/N)') -notmatch '^(y|yes)$') { throw 'Cancelled.' }
}

$suffix = [BitConverter]::ToString([Security.Cryptography.SHA1]::Create().ComputeHash([Text.Encoding]::UTF8.GetBytes("$SubscriptionId/$ResourceGroup"))).Replace('-', '').Substring(0, 6).ToLowerInvariant()
if ([string]::IsNullOrWhiteSpace($FoundryName)) { $FoundryName = "$Prefix-foundry-$suffix" }
$searchName = "$Prefix-search-$suffix"
$workspaceName = "$Prefix-law"
$insightsName = "$Prefix-appi"

$existingAccounts = @(Invoke-AzJson cognitiveservices account list --subscription $SubscriptionId)
$existingAccount = $existingAccounts | Where-Object { $_.name -eq $FoundryName -and $_.resourceGroup -eq $ResourceGroup }
$existingDeployments = @()
if ($existingAccount) {
    if ($existingAccount.kind -ne 'AIServices') {
        throw "'$FoundryName' exists but is a '$($existingAccount.kind)' account, not a Foundry (AIServices) resource. Choose another -FoundryName."
    }
    if ($existingAccount.location -ne $FoundryLocation) {
        throw "The existing Foundry resource is in $($existingAccount.location), not $FoundryLocation. Specify its actual -FoundryLocation."
    }
    if ($existingAccount.properties.provisioningState -ne 'Succeeded') {
        throw "Foundry resource '$FoundryName' is still $($existingAccount.properties.provisioningState). Wait for Azure to finish, then rerun; no deployments have been changed."
    }
    $existingDeployments = @(Invoke-AzJson cognitiveservices account deployment list --subscription $SubscriptionId --resource-group $ResourceGroup --name $FoundryName)
}
if (-not $SkipSearch) {
    $freeSearchServices = @(Invoke-AzJson resource list --subscription $SubscriptionId --resource-type Microsoft.Search/searchServices) |
        Where-Object { $_.sku.name -eq 'free' }
    $unrelatedSearch = $freeSearchServices | Where-Object { $_.name -ne $searchName -or $_.resourceGroup -ne $ResourceGroup }
    if ($unrelatedSearch) {
        throw "The subscription already has a Free search service outside this demo. It will not be reused or modified: $($unrelatedSearch.name -join ', ')."
    }
}

Write-Step 'Registering the resource providers'
foreach ($namespace in 'Microsoft.CognitiveServices', 'Microsoft.Search', 'Microsoft.OperationalInsights', 'Microsoft.Insights') {
    $state = Invoke-Az provider show --subscription $SubscriptionId --namespace $namespace --query registrationState -o tsv
    if ($state -ne 'Registered') {
        Write-Detail "registering $namespace (this can take a couple of minutes)"
        Invoke-Az provider register --subscription $SubscriptionId --namespace $namespace --wait -o none
    }
}

Write-Step "Checking the model catalog and your free quota in $FoundryLocation"
$catalog = @(Invoke-AzJson cognitiveservices model list --subscription $SubscriptionId --location $FoundryLocation)
$usages = @(Invoke-AzJson cognitiveservices usage list --subscription $SubscriptionId --location $FoundryLocation)

# Newest non-deprecated version of the model, on the cheapest-to-get SKU that still has free quota.
function Resolve-Deployment([string] $Model, [int] $Wanted) {
    $existing = $existingDeployments | Where-Object { $_.name -eq $Model -and $_.properties.model.name -eq $Model }
    if ($existing) {
        return [pscustomobject]@{
            Name = $Model; Version = $existing.properties.model.version; Sku = $existing.sku.name; Capacity = $existing.sku.capacity
        }
    }
    $options = foreach ($entry in $catalog) {
        if ($entry.kind -ne 'AIServices' -or $entry.model.format -ne 'OpenAI' -or $entry.model.name -ne $Model) { continue }
        if ($entry.model.lifecycleStatus -in 'Deprecating', 'Deprecated') { continue }
        foreach ($sku in $entry.model.skus) {
            if ($sku.name -notin 'GlobalStandard', 'Standard') { continue }
            if ($sku.deprecationDate -and ([datetime]$sku.deprecationDate) -lt (Get-Date)) { continue }
            $usage = $usages | Where-Object { $_.name.value -eq $sku.usageName } | Select-Object -First 1
            $free = if ($usage) { [int][math]::Floor($usage.limit - $usage.currentValue) } else { 0 }
            $capacity = [math]::Min($Wanted, $free)
            if ($sku.capacity.maximum) { $capacity = [math]::Min($capacity, [int]$sku.capacity.maximum) }
            [pscustomobject]@{
                Name = $Model; Version = $entry.model.version; Sku = $sku.name; Capacity = $capacity
                Order = $(if ($sku.name -eq 'GlobalStandard') { 0 } else { 1 })
            }
        }
    }
    $options | Where-Object { $_.Capacity -gt 0 } |
        Sort-Object Order, @{ Expression = 'Version'; Descending = $true } | Select-Object -First 1
}

$wanted = @(
    @{ Model = $ChatModel; Capacity = $ChatCapacity; Required = $true; Role = 'chat' },
    @{ Model = $EmbeddingModel; Capacity = $EmbeddingCapacity; Required = $true; Role = 'embeddings' }
)
if ($SecondChatModel -and $SecondChatModel -ne $ChatModel) {
    $wanted += @{ Model = $SecondChatModel; Capacity = [math]::Max(10, [int]($ChatCapacity / 2)); Required = $false; Role = 'second chat (compare scenario)' }
}

$deployments = @()
foreach ($item in $wanted) {
    $found = Resolve-Deployment $item.Model $item.Capacity
    if ($found) {
        Write-Detail "$($item.Role): $($found.Name) $($found.Version), $($found.Sku), capacity $($found.Capacity)"
        $deployments += [pscustomobject]@{ Role = $item.Role; Name = $found.Name; Version = $found.Version; Sku = $found.Sku; Capacity = $found.Capacity }
    }
    elseif ($item.Required) {
        throw "'$($item.Model)' ($($item.Role)) is not available for new deployments in $FoundryLocation with free quota. Check 'az cognitiveservices model list' and 'az cognitiveservices usage list', or change -FoundryLocation / -ChatModel / -EmbeddingModel."
    }
    else {
        Write-Warning "'$($item.Model)' ($($item.Role)) is not available in $FoundryLocation with free quota: skipping it."
    }
}

Write-Step "Creating the resource group $ResourceGroup"
Invoke-Az group create --subscription $SubscriptionId --name $ResourceGroup --location $Location --tags purpose=netcoreconf-barcelona-2026-demos -o none

Write-Step "Creating the Foundry resource $FoundryName and project $ProjectName"
if (-not $existingAccount) {
    Invoke-Az cognitiveservices account create --subscription $SubscriptionId --resource-group $ResourceGroup --name $FoundryName --location $FoundryLocation `
        --kind AIServices --sku S0 --custom-domain $FoundryName --allow-project-management --assign-identity --yes -o none
}
$projects = @(Invoke-AzJson cognitiveservices account project list --subscription $SubscriptionId --resource-group $ResourceGroup --name $FoundryName)
if (-not ($projects | Where-Object { $_.name -eq $ProjectName -or $_.name -like "*/$ProjectName" })) {
    Invoke-Az cognitiveservices account project create --subscription $SubscriptionId --resource-group $ResourceGroup --name $FoundryName `
        --project-name $ProjectName --location $FoundryLocation --display-name 'NetCoreConf Barcelona 2026 demos' --assign-identity -o none
}
foreach ($deployment in $deployments) {
    Write-Detail "deployment $($deployment.Name)"
    Invoke-Az cognitiveservices account deployment create --subscription $SubscriptionId --resource-group $ResourceGroup --name $FoundryName `
        --deployment-name $deployment.Name --model-name $deployment.Name --model-version $deployment.Version --model-format OpenAI `
        --sku-name $deployment.Sku --sku-capacity $deployment.Capacity -o none
}
$foundryId = Invoke-Az cognitiveservices account show --subscription $SubscriptionId --resource-group $ResourceGroup --name $FoundryName --query id -o tsv
$openAiEndpoint = "https://$FoundryName.openai.azure.com/"
$projectEndpoint = "https://$FoundryName.services.ai.azure.com/api/projects/$ProjectName"
$openAiKey = Invoke-Az cognitiveservices account keys list --subscription $SubscriptionId --resource-group $ResourceGroup --name $FoundryName --query key1 -o tsv

$searchEndpoint = $null
$searchKey = $null
if (-not $SkipSearch) {
    Write-Step 'Creating Azure AI Search (Free tier)'
    if ($freeSearchServices) {
        Write-Detail "reusing this demo's Free service '$searchName'"
    }
    else {
        Invoke-Az search service create --subscription $SubscriptionId --resource-group $ResourceGroup --name $searchName --location $SearchLocation --sku free -o none
        Write-Detail "created $searchName in $SearchLocation"
    }
    $searchEndpoint = "https://$searchName.search.windows.net"
    $searchKey = Invoke-Az search admin-key show --subscription $SubscriptionId --resource-group $ResourceGroup --service-name $searchName --query primaryKey -o tsv
}

Write-Step 'Creating Log Analytics and Application Insights'
Invoke-Az extension add --name application-insights --yes -o none
Invoke-Az monitor log-analytics workspace create --subscription $SubscriptionId --resource-group $ResourceGroup --workspace-name $workspaceName --location $Location --sku PerGB2018 --quota 0.5 -o none
$workspaceId = Invoke-Az monitor log-analytics workspace show --subscription $SubscriptionId --resource-group $ResourceGroup --workspace-name $workspaceName --query id -o tsv
Invoke-Az monitor app-insights component create --subscription $SubscriptionId --resource-group $ResourceGroup --app $insightsName --location $Location --kind web --application-type web --workspace $workspaceId -o none
$insightsConnection = Invoke-Az monitor app-insights component show --subscription $SubscriptionId --resource-group $ResourceGroup --app $insightsName --query connectionString -o tsv
$insightsId = Invoke-Az monitor app-insights component show --subscription $SubscriptionId --resource-group $ResourceGroup --app $insightsName --query id -o tsv

Write-Step 'Connecting Application Insights to the Foundry project (Tracing)'
$connectionBody = @{
    properties = @{
        category      = 'AppInsights'
        target        = $insightsId
        authType      = 'ApiKey'
        isSharedToAll = $false
        credentials   = @{ key = $insightsConnection }
        metadata      = @{ ApiType = 'Azure'; ResourceId = $insightsId }
    }
} | ConvertTo-Json -Depth 5
$connectionFile = [IO.Path]::GetTempFileName()
try {
    [IO.File]::WriteAllText($connectionFile, $connectionBody, (New-Object Text.UTF8Encoding($false)))
    Invoke-Az rest --subscription $SubscriptionId --method put --url "https://management.azure.com$foundryId/projects/$ProjectName/connections/$insightsName`?api-version=2025-06-01" `
        --body "@$connectionFile" --headers 'Content-Type=application/json' -o none
}
finally { Remove-Item -LiteralPath $connectionFile -Force }

Write-Step 'Writing the settings files (git-ignored)'
$chat = ($deployments | Where-Object { $_.Role -eq 'chat' }).Name
$second = ($deployments | Where-Object { $_.Role -like 'second chat*' }).Name
$embeddings = ($deployments | Where-Object { $_.Role -eq 'embeddings' }).Name

Write-TextFile (Join-Path $codeRoot 'Telemetry\.env') (@(
        "AOAI_ENDPOINT=$openAiEndpoint", "AOAI_GPT_MODEL=$chat", "AOAI_API_KEY=$openAiKey", "APP_INSIGHTS_CONNECTION_STRING=$insightsConnection", ''
    ) -join "`r`n")

Write-TextFile (Join-Path $codeRoot 'AgentEvalDemo\.env') (@(
        "AOAI_ENDPOINT=$openAiEndpoint", "AOAI_GPT_MODEL=$chat", "AOAI_API_KEY=$openAiKey",
        "AOAI_GPT_MODEL_2=$second", "AOAI_EMBEDDING_MODEL=$embeddings", ''
    ) -join "`r`n")

$monitoring = Get-Content (Join-Path $codeRoot 'Monitoring\hostsettings.TEMPLATE.json') -Raw | ConvertFrom-Json
$monitoring.ApplicationInsights.ConnectionString = $insightsConnection
$monitoring.OpenAi.ApiEndpoint = $openAiEndpoint
$monitoring.OpenAi.ApiKey = $openAiKey
$monitoring.OpenAi.ChatModelName = $chat
$monitoring.OpenAi.EmbeddingsModelName = $embeddings
Write-TextFile (Join-Path $codeRoot 'Monitoring\hostsettings.json') ($monitoring | ConvertTo-Json -Depth 10)

$evaluationDir = Join-Path $codeRoot 'Evaluation\Abyx.AI.EvaluationTests'
$evaluation = Get-Content (Join-Path $evaluationDir 'testsettings.template.json') -Raw | ConvertFrom-Json
$evaluation.StorageRootPath = Join-Path $codeRoot 'output\evaluation'
$services = $evaluation.KernelMemory.Services
$services.AzureOpenAIEmbedding.Endpoint = $openAiEndpoint
$services.AzureOpenAIEmbedding.APIKey = $openAiKey
$services.AzureOpenAIEmbedding.Deployment = $embeddings
$services.AzureOpenAIText.Endpoint = $openAiEndpoint
$services.AzureOpenAIText.APIKey = $openAiKey
$services.AzureOpenAIText.Deployment = $chat
if ($searchEndpoint) {
    $services.AzureAISearch.Endpoint = $searchEndpoint
    $services.AzureAISearch.APIKey = $searchKey
}
if ($searchEndpoint) {
    Write-TextFile (Join-Path $evaluationDir 'testsettings.json') ($evaluation | ConvertTo-Json -Depth 10)
}
else {
    Write-Warning 'Evaluation settings were not written because -SkipSearch was specified.'
}

Write-Step 'Done'
Write-Detail "Resource group:       $ResourceGroup ($Location)"
Write-Detail "Foundry resource:     $FoundryName ($FoundryLocation)"
Write-Detail "Models endpoint:      $openAiEndpoint"
Write-Detail "Foundry project:      $projectEndpoint"
Write-Detail "Foundry portal:       https://ai.azure.com"
Write-Detail "Deployments:          $((($deployments | ForEach-Object { $_.Name }) -join ', '))"
if ($searchEndpoint) { Write-Detail "Azure AI Search:      $searchEndpoint" }
Write-Detail "Application Insights: $insightsName"
Write-Detail "Clean up with:        az group delete --subscription $SubscriptionId --name $ResourceGroup --yes"
