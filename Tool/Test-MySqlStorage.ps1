[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$ConfigPath,
    [Parameter(Mandatory=$true)][ValidatePattern('^(?:[0-9a-fA-F]{40}|[0-9a-fA-F]{64})$')][string]$ExpectedCommit
)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'This gate requires Windows and system PowerShell 5.1.' }
$taskRoot = [IO.Path]::GetFullPath((Split-Path -Parent $PSScriptRoot))
$taskProfilePath = [IO.Path]::GetFullPath($ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($ConfigPath))
$taskRootPrefix = $taskRoot.TrimEnd('\','/') + [IO.Path]::DirectorySeparatorChar
if ($taskProfilePath.StartsWith($taskRootPrefix,[StringComparison]::OrdinalIgnoreCase) -or
    ![IO.File]::Exists($taskProfilePath)) {
    throw 'Supply an existing disposable MySQL profile outside this checkout.'
}
try {
    $taskProfile = [IO.File]::ReadAllText($taskProfilePath) | ConvertFrom-Json
    $taskUuid = [Guid]::Empty
    if ($taskProfile.database -cnotmatch '^s9a1_test_[a-zA-Z0-9_]{1,54}$' -or
        ![Guid]::TryParse([string]$taskProfile.serverUuid,[ref]$taskUuid) -or $taskUuid -eq [Guid]::Empty -or
        $taskProfile.connectionString -isnot [string] -or [string]::IsNullOrWhiteSpace($taskProfile.connectionString)) {
        throw 'Invalid test profile.'
    }
} catch {
    # A JSON parse error can include input text. Keep its details out of CI logs.
    throw 'The disposable MySQL test profile has invalid JSON or required fields.'
} finally {
    $taskProfile = $null
}

function Assert-TestCheckout {
    $taskHead = & git -C $taskRoot rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0 -or $taskHead -ne $ExpectedCommit) {
        throw 'The test checkout does not match the reviewed commit.'
    }
    $taskChanges = & git -C $taskRoot status --porcelain --untracked-files=all
    if ($LASTEXITCODE -ne 0 -or $taskChanges) {
        throw 'The MySQL gate requires a clean checkout of the reviewed commit.'
    }
}

# Keep an explicit selection. A missing or renamed group must fail the gate.
$taskGroups = @(
    'MySqlLiveConnectionTests','MySqlSchemaLifecycleTests','MySqlSchemaTests','MySqlFoundationTests',
    'CounterTests','MySqlCounterTests','SharedBoundaryTests','CommitDiagnosticTests','PublicationTests',
    'MySqlLocalEntryTests','MySqlLocalEntryIdentityTests','LocalEntryMySql','LocalCharacterRenameMySql','LocalCharacterSlotMySql','LocalGameplayRulesMySql','MySqlLocalEntryReadTests','MySqlLocalEntryFactsTests',
    'MySqlReceiptJsonTests','MySqlLocalAssetsTests','LocalPremiumMySql','LocalSkillMasterMySql','LocalSkillStyleMySql','LocalSkillStylePurchaseMySql','AssetsMySql','MySqlHostStartupTests','MySqlBatStartStop','MySqlGmIdentityTests',
    'MySqlReleaseInitializationTests','MySqlLegacyGmReconciliationTests','LegacyGmReconciliationCommandTests',
    'MySqlStorageActivationTests','GameplayAssetsMySql','PlayerMailMySql','MySqlAssetConcurrency','GameplayFullFlowMySql',
    'NpcPurchaseMySql','FateExchangeStorageMySql','BattlePassMissionStorageTests','BattlePassMySql','InventoryExpansionMySql','RewardCarryingTests','AssetCarryingMySql','WestCoastSaleMySql',
    'FateExchangeGameMySql','FateExchangeTcpMySql','FateRewardBoxGameMySql','FateRewardBoxTcpMySql','FateStoryCloseMySql','FateRulesMySql','FateHostMySql',
    'CommonInventoryMySql','FateBoxMySql','FateIntroductionMySql','FateStorageMySql','EquipmentAssetsMySql','QuestCinematicMySql','QuestTicketTransactionMySql',
    'OffhandWeaponMySql','LocalCrystalPremiumMySql','LocalGmAcquisitionMySql',
    'LocalDungeonSettlementMySql','AbaddonMySql','RubyCurseMySql','RubyExtensionMySql','StormLaneMySql',
    'MainlineQuestionMySql','DungeonDropIntegrationMySql','DungeonDropMySql',
    'DplQuestTicketMySql','QuestTicketResourceMySql','MainlineCinematicMySql','MainlineCommunicatorMySql','QuestCallbackReplayMySql',
    'DungeonCombatMySql','DungeonPassiveCombatMySql','MainlineApcMySql','EquipmentEnchantMySql',
    'MainlineQuestDropMySql','QuestDungeonCompletionMySql','QuestDungeonCompletionActualPvfMySql',
    'AbsoluteAvatarMySql','AvatarCompoundMySql','UniqueAvatarMySql','AvatarEmblemMySql','EmblemCompoundMySql','EmblemCompoundActualMySql',
    'AvatarDisassemblyMySql','AvatarAbilityChangeMySql','AvatarCloneMoveMySql','AvatarDrillMySql','AvatarDyeMySql',
    'PetCareMySql','PetGrowthMySql','PetRenameMySql','PetConsumableMySql','AuraSkinMySql','AuraSkinActualPvfMySql',
    'AutomaticRepairMySql','CargoStageGiftMySql','ContainerCouponMySql','OculusEntryMySql','OculusEntryLedgerMySql','OculusGuideBindingMySql','OculusPartyMySql',
    'OculusBossDropMySql','OculusBossEquipmentTests','OculusBossEquipmentMySql','OculusCoinMySql','OculusCommerceMySql','TownTransitionMySql','SharedMaterialStorageMySql',
    'OculusLayoutMySql','OculusRepairMySql','OculusRetreatMySql','OculusRitualMySql','OculusRitualTcpMySql','OculusSceneRulesMySql','OculusSettlementMySql',
    'LocalCrystalContractMySql','LocalCrystalContractHostMySql','BattlePassCombatProofMySql','BattlePassSocialMySql','LocalWeaponMySql',
    'RevivalMySql','BuiltInPotionMySql','NativePercentPotionTests','NativePercentPotionMySql','NativeStatPotionMySql','StatusRecoveryPotionMySql','HpMpRecoveryMySql',
    'FatigueItemTests','FatigueItemMySql','FatigueItemActualMySql','FatigueItemProtocolTests','FatigueItemProtocolMySql',
    'NativeApcPotionTests','NativeApcPotionMySql','SkillMaterialConsumptionMySql','LocalQualityBoxTests','LocalQualityBoxMySql',
    'LocalRandomBoxTests','LocalRandomBoxMySql','LocalLotteryTests','LocalLotteryMySql','LocalAncientHeroLuckyBoxHostTests',
    'WisdomTransactionsMySql','LocalGmCeraMySql','GmWebMySql','LocalGmGameMySql','LocalGmSpecialTests','LocalTeleportMySql','LocalGmHostMySql',
    'LocalAncientHeroLuckyBoxMySql','LocalAncientHeroLuckyBoxStorageTests',
    'AccountCargoGoldMySql','AvatarConversionMySql','CashAccountCargoMySql','CashActionSourceMySql',
    'CashAvatarCapacityMySql','CashAvatarPeriodMySql','CashAvatarTradeMySql','CashCargoMySql',
    'CashCouponPurchaseMySql','CashFatigueProtocolMySql','CashFatiguePurchaseMySql','CashFreeWeeklyPurchaseMySql',
    'CashGoldPurchaseMySql','CashMonthlyPurchaseIntegrationMySql','CashNameTagIntegrationMySql','CashOrdinaryPurchaseMySql',
    'CashOwlPurchaseMySql','CashPetCapsulePurchaseMySql','CashWeeklyCalendarMigrationMySql','CommerceIntegrationMySql',
    'EquipmentCraftMySql','EquipmentRepairMySql','ExperienceBookMySql','ExperienceItemProtocolMySql',
    'InventoryDiscardMySql','ItemQuickSlotsMySql','LevelTicketMySql','MonthlyGiftSourceMySql',
    'PotionMySql','SeriaExchangeMySql','SpecialAssetsIntegrationMySql'
)
$taskPrevious = [Environment]::GetEnvironmentVariable('S9A1_MYSQL_TEST_CONFIG','Process')
Push-Location -LiteralPath $taskRoot
try {
    Assert-TestCheckout
    [Environment]::SetEnvironmentVariable('S9A1_MYSQL_TEST_CONFIG',$taskProfilePath,'Process')
    $taskStarted = [DateTimeOffset]::UtcNow
    $taskPvfEvidence = Join-Path $taskRoot 'Server/Data/Pvf'
    & (Join-Path $taskRoot 'Tool/Commands/TEST.bat') --suite full --group ($taskGroups -join ',') --evidence-root $taskPvfEvidence
    if ($LASTEXITCODE -ne 0) { throw "MySQL service regression failed (exit=$LASTEXITCODE)." }
    $taskReportPath = Join-Path $taskRoot 'Server/artifacts/test-results/latest-full-selected.json'
    $taskReport = [IO.File]::ReadAllText($taskReportPath) | ConvertFrom-Json
    if ($taskReport.Build.Source.SourceCommit -ne $ExpectedCommit -or $taskReport.Build.Source.Configuration -ne 'Release' -or
        $taskReport.Suite -ne 'full' -or $taskReport.Selection.Mode -ne 'filtered' -or
        ($taskReport.Selection.Groups -join ',') -ne ($taskGroups -join ',') -or
        [DateTimeOffset]$taskReport.Time -lt $taskStarted -or $taskReport.Total -lt $taskGroups.Count -or
        $taskReport.Passed -ne $taskReport.Total -or $taskReport.Failed -ne 0) {
        throw 'The MySQL service report does not match this gate invocation.'
    }
    & dotnet run --project (Join-Path $taskRoot 'Tool/LegacySqliteImport/tests/Serve100.LegacySqliteImport.Tests.csproj') --configuration Release -- --mysql
    if ($LASTEXITCODE -ne 0) { throw "MySQL offline import regression failed (exit=$LASTEXITCODE)." }
    Assert-TestCheckout
    Write-Host ('MySQL gate passed for {0}; service {1}/{1}, {2} assertions.' -f $ExpectedCommit,$taskReport.Passed,$taskReport.Assertions)
} finally {
    [Environment]::SetEnvironmentVariable('S9A1_MYSQL_TEST_CONFIG',$taskPrevious,'Process')
    Pop-Location
}
