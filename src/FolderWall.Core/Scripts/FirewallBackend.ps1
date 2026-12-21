[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$RequestPath
)

# Backend di FolderWall.
# Esegue esclusivamente operazioni Windows Defender Firewall tramite i cmdlet
# NetSecurity inclusi in Windows PowerShell 5.1. Non modifica impostazioni
# globali del firewall e non tocca regole che non appartengono al gruppo
# ricevuto nel file di richiesta.

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$EventPrefix = 'FolderWall_EVENT:'
$ResultPrefix = 'FolderWall_RESULT:'

try {
    [Console]::OutputEncoding = New-Object System.Text.UTF8Encoding($false)
}
catch {
    # Irrilevante ai fini dell'operazione.
}

function Write-Event {
    param($EventData)
    $line = $EventPrefix + ($EventData | ConvertTo-Json -Compress -Depth 6)
    [Console]::Out.WriteLine($line)
    [Console]::Out.Flush()
}

function Write-Final {
    param($ResultData)
    $line = $ResultPrefix + ($ResultData | ConvertTo-Json -Compress -Depth 10)
    [Console]::Out.WriteLine($line)
    [Console]::Out.Flush()
}

function ConvertTo-StrictBool {
    param($Value)
    if ($null -eq $Value) {
        return $false
    }
    if ($Value -is [bool]) {
        return $Value
    }
    $text = [string]$Value
    if ($text -ieq 'True' -or $text -eq '1') {
        return $true
    }
    return $false
}

function New-ErrorList {
    return ,(New-Object System.Collections.Generic.List[object])
}

function Add-OperationError {
    param(
        $Errors,
        [string]$Operation,
        [string]$Target,
        [string]$Message
    )
    $Errors.Add([ordered]@{
        Operation = $Operation
        Target = $Target
        Message = $Message
    })
}

function Get-AppRules {
    param([string]$GroupName)

    # Get-NetFirewallRule genera un errore non terminante quando il gruppo non
    # esiste ancora (situazione normale prima della prima attivazione). Quello
    # specifico "non trovato" va ignorato; altri errori reali vanno propagati.
    $getErrors = @()
    $found = @(Get-NetFirewallRule -Group $GroupName -ErrorAction SilentlyContinue -ErrorVariable +getErrors)
    foreach ($err in @($getErrors)) {
        $message = ''
        try { $message = [string]$err.Exception.Message } catch { }
        $fqid = ''
        try { $fqid = [string]$err.FullyQualifiedErrorId } catch { }
        if ($fqid -like 'CmdletizationQuery_NotFound*') { continue }
        if ($message -like 'No MSFT_NetFirewallRule objects found*') { continue }
        if ($message -like '*No MSFT_NetFirewallRule objects were found*') { continue }
        if ($message -like '*Impossibile trovare*MSFT_NetFirewallRule*') { continue }
        throw $err.Exception
    }
    return $found
}

function Invoke-Inspect {
    param($Request)

    $group = [string]$Request.Group
    $includeConflicts = ConvertTo-StrictBool $Request.IncludeAllowConflicts
    $rulesOut = New-Object System.Collections.Generic.List[object]
    $profilesOut = New-Object System.Collections.Generic.List[object]
    $conflictsOut = New-Object System.Collections.Generic.List[object]
    $readErrors = New-Object System.Collections.Generic.List[string]

    $ruleObjects = @(Get-AppRules -GroupName $group)
    $bulkFiltersOk = $true
    $appProgramById = @{}
    $protocolById = @{}
    if ($ruleObjects.Count -gt 0) {
        try {
            # Lettura unica di tutti i filtri e join in memoria per InstanceID.
            # Evita due chiamate pipeline per ogni regola (con 460 regole il
            # controllo successivo all'attivazione diventava lentissimo).
            foreach ($filter in @(Get-NetFirewallApplicationFilter -ErrorAction Stop)) {
                $appProgramById[[string]$filter.InstanceID] = [string]$filter.Program
            }
            foreach ($filter in @(Get-NetFirewallPortFilter -ErrorAction Stop)) {
                $protocolById[[string]$filter.InstanceID] = [string]$filter.Protocol
            }
        }
        catch {
            $bulkFiltersOk = $false
        }
    }
    foreach ($rule in $ruleObjects) {
        try {
            $program = ''
            $protocol = ''
            if ($bulkFiltersOk) {
                $id = [string]$rule.InstanceID
                if ($appProgramById.ContainsKey($id)) { $program = [string]$appProgramById[$id] }
                if ($protocolById.ContainsKey($id)) { $protocol = [string]$protocolById[$id] }
            }
            else {
                $appFilter = $rule | Get-NetFirewallApplicationFilter -ErrorAction Stop
                $portFilter = $rule | Get-NetFirewallPortFilter -ErrorAction Stop
                $program = [string]$appFilter.Program
                $protocol = [string]$portFilter.Protocol
            }
            $rulesOut.Add([ordered]@{
                Name = [string]$rule.Name
                DisplayName = [string]$rule.DisplayName
                Description = [string]$rule.Description
                Group = [string]$rule.Group
                Enabled = ConvertTo-StrictBool $rule.Enabled
                Direction = [string]$rule.Direction
                Action = [string]$rule.Action
                Profile = [string]$rule.Profile
                Program = $program
                Protocol = $protocol
            })
        }
        catch {
            $readErrors.Add("$([string]$rule.Name): $($_.Exception.Message)")
        }
    }

    $profileObjects = @(Get-NetFirewallProfile -PolicyStore ActiveStore -ErrorAction Stop)
    foreach ($profile in $profileObjects) {
        $profilesOut.Add([ordered]@{
            Name = [string]$profile.Name
            Enabled = ConvertTo-StrictBool $profile.Enabled
        })
    }

    $serviceRunning = $false
    try {
        $service = Get-Service -Name 'mpssvc' -ErrorAction Stop
        $serviceRunning = ([string]$service.Status -eq 'Running')
    }
    catch {
        $readErrors.Add("Servizio mpssvc: $($_.Exception.Message)")
    }

    if ($includeConflicts -and $Request.Programs) {
        $programSet = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
        foreach ($program in @($Request.Programs)) {
            if (-not [string]::IsNullOrWhiteSpace([string]$program)) {
                [void]$programSet.Add([string]$program)
            }
        }

        if ($programSet.Count -gt 0) {
            # Le regole di autorizzazione in uscita preesistenti vengono solo
            # lette e segnalate come avviso. Le regole Block esplicite hanno
            # precedenza su quelle Allow ordinarie.
            try {
                $allowRules = @(Get-NetFirewallRule -Direction Outbound -Action Allow -Enabled True -ErrorAction SilentlyContinue)
                if ($allowRules.Count -gt 0) {
                    $allowById = @{}
                    foreach ($allowRule in $allowRules) {
                        $allowById[[string]$allowRule.InstanceID] = $allowRule
                    }
                    # Una sola lettura di tutti i filtri applicazione e join in memoria
                    # per InstanceID: molto piu veloce del pipeline regola per regola.
                    $allAppFilters = @(Get-NetFirewallApplicationFilter -ErrorAction Stop)
                    foreach ($appFilter in $allAppFilters) {
                        $id = [string]$appFilter.InstanceID
                        if (-not $allowById.ContainsKey($id)) { continue }
                        $allowProgram = [string]$appFilter.Program
                        if ([string]::IsNullOrWhiteSpace($allowProgram)) { continue }
                        if (-not $programSet.Contains($allowProgram)) { continue }
                        $allowRule = $allowById[$id]
                        $conflictsOut.Add([ordered]@{
                            Name = [string]$allowRule.Name
                            DisplayName = [string]$allowRule.DisplayName
                            Description = [string]$allowRule.Description
                            Group = [string]$allowRule.Group
                            Enabled = ConvertTo-StrictBool $allowRule.Enabled
                            Direction = [string]$allowRule.Direction
                            Action = [string]$allowRule.Action
                            Profile = [string]$allowRule.Profile
                            Program = $allowProgram
                            Protocol = ''
                        })
                    }
                }
            }
            catch {
                $readErrors.Add("Ricerca regole Allow preesistenti: $($_.Exception.Message)")
            }
        }
    }

    Write-Final ([ordered]@{
        Success = $true
        Rules = $rulesOut.ToArray()
        Profiles = $profilesOut.ToArray()
        ConflictingAllowRules = $conflictsOut.ToArray()
        ReadErrors = $readErrors.ToArray()
        ServiceRunning = $serviceRunning
    })
}

function Get-RuleWireFields {
    param($Item, [string]$Group)

    $name = [string]$Item.Name
    $displayName = [string]$Item.DisplayName
    $description = [string]$Item.Description
    $program = [string]$Item.Program
    $direction = [string]$Item.Direction

    if ([string]::IsNullOrWhiteSpace($name) -or [string]::IsNullOrWhiteSpace($program)) {
        throw 'Voce di regola incompleta.'
    }
    if ($direction -ne 'Inbound' -and $direction -ne 'Outbound') {
        throw "Direzione non valida per $name : $direction"
    }
    # Windows PowerShell 5.1 (.NET Framework) non espone Path.IsPathFullyQualified.
    if ($program -notmatch '^[A-Za-z]:\\') {
        throw "Percorso programma non assoluto per $name : $program"
    }

    return [ordered]@{
        Name = $name
        DisplayName = $displayName
        Description = $description
        Program = $program
        Direction = $direction
        Group = $Group
    }
}

function Invoke-ApplyPlan {
    param($Request)

    $group = [string]$Request.Group
    $createItems = @($Request.Create)
    $updateItems = @($Request.Update)
    $removeItems = @($Request.Remove)
    $total = $createItems.Count + $updateItems.Count + $removeItems.Count
    $done = 0
    $created = 0
    $updated = 0
    $removed = 0
    $errors = New-ErrorList

    foreach ($raw in $updateItems) {
        $target = [string]$raw.Name
        try {
            $fields = Get-RuleWireFields -Item $raw -Group $group
            $existing = Get-NetFirewallRule -Name $fields.Name -ErrorAction Stop
            if ([string]$existing.Group -ne $group) {
                throw "Rifiutato l'aggiornamento: la regola non appartiene al gruppo $group."
            }
            Set-NetFirewallRule `
                -Name $fields.Name `
                -NewDisplayName $fields.DisplayName `
                -Description $fields.Description `
                -Enabled True `
                -Profile Any `
                -Direction $fields.Direction `
                -Action Block `
                -Protocol Any `
                -Program $fields.Program `
                -ErrorAction Stop
            $updated++
        }
        catch {
            Add-OperationError -Errors $errors -Operation 'Update' -Target $target -Message $_.Exception.Message
        }
        $done++
        Write-Event @{ Type = 'Progress'; Phase = 'Apply'; Operation = 'Update'; Done = $done; Total = $total; Target = $target }
    }

    foreach ($raw in $createItems) {
        $target = [string]$raw.Name
        try {
            $fields = Get-RuleWireFields -Item $raw -Group $group
            New-NetFirewallRule `
                -Name $fields.Name `
                -DisplayName $fields.DisplayName `
                -Description $fields.Description `
                -Group $group `
                -Enabled True `
                -Profile Any `
                -Direction $fields.Direction `
                -Action Block `
                -Protocol Any `
                -Program $fields.Program `
                -ErrorAction Stop | Out-Null
            $created++
        }
        catch {
            Add-OperationError -Errors $errors -Operation 'Create' -Target $target -Message $_.Exception.Message
        }
        $done++
        Write-Event @{ Type = 'Progress'; Phase = 'Apply'; Operation = 'Create'; Done = $done; Total = $total; Target = $target }
    }

    foreach ($rawName in $removeItems) {
        $target = [string]$rawName
        try {
            $existing = Get-NetFirewallRule -Name $target -ErrorAction Stop
            if ([string]$existing.Group -ne $group) {
                throw "Rifiutata la rimozione: la regola non appartiene al gruppo $group."
            }
            Remove-NetFirewallRule -Name $target -ErrorAction Stop
            $removed++
        }
        catch {
            Add-OperationError -Errors $errors -Operation 'Remove' -Target $target -Message $_.Exception.Message
        }
        $done++
        Write-Event @{ Type = 'Progress'; Phase = 'Apply'; Operation = 'Remove'; Done = $done; Total = $total; Target = $target }
    }

    Write-Final ([ordered]@{
        Success = ($errors.Count -eq 0)
        Created = $created
        Updated = $updated
        Removed = $removed
        Errors = $errors.ToArray()
    })
}

function Invoke-RemoveGroup {
    param($Request)

    $group = [string]$Request.Group
    $rules = @(Get-AppRules -GroupName $group)
    $total = $rules.Count
    $done = 0
    $removed = 0
    $errors = New-ErrorList

    foreach ($rule in $rules) {
        $target = [string]$rule.Name
        try {
            if ([string]$rule.Group -ne $group) {
                throw "Rifiutata la rimozione: la regola non appartiene al gruppo $group."
            }
            Remove-NetFirewallRule -Name $target -ErrorAction Stop
            $removed++
        }
        catch {
            Add-OperationError -Errors $errors -Operation 'Remove' -Target $target -Message $_.Exception.Message
        }
        $done++
        Write-Event @{ Type = 'Progress'; Phase = 'Remove'; Operation = 'Remove'; Done = $done; Total = $total; Target = $target }
    }

    Write-Final ([ordered]@{
        Success = ($errors.Count -eq 0)
        Removed = $removed
        Errors = $errors.ToArray()
    })
}

try {
    $request = Get-Content -LiteralPath $RequestPath -Raw -Encoding UTF8 | ConvertFrom-Json
    $action = [string]$request.Action
    $group = [string]$request.Group

    if ([string]::IsNullOrWhiteSpace($group)) {
        throw 'Gruppo firewall mancante nella richiesta.'
    }
    if ($group -notmatch '^[A-Za-z0-9_.-]+$') {
        throw "Nome gruppo non valido: $group"
    }

    switch ($action) {
        'Inspect' { Invoke-Inspect -Request $request }
        'ApplyPlan' { Invoke-ApplyPlan -Request $request }
        'RemoveGroup' { Invoke-RemoveGroup -Request $request }
        default { throw "Azione backend sconosciuta: $action" }
    }
    exit 0
}
catch {
    $message = $_.Exception.Message
    if ([string]::IsNullOrWhiteSpace($message)) {
        $message = [string]$_
    }
    Write-Final ([ordered]@{
        Success = $false
        Error = $message
        ErrorType = $_.Exception.GetType().FullName
        Errors = @()
        Rules = @()
        Profiles = @()
        ConflictingAllowRules = @()
        ReadErrors = @()
        ServiceRunning = $false
        Created = 0
        Updated = 0
        Removed = 0
    })
    exit 1
}
