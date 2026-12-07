using System.Text;
using System.Text.Json;
using SptDataDiff.Core.Models;

namespace SptDataDiff.Tests.Fixtures;

public sealed class TestSptDataBuilder : IDisposable
{
    public static readonly MongoId RootNodeId = Id(0x01);
    public static readonly MongoId KeyNodeId = Id(0x02);
    public static readonly MongoId MechKeyNodeId = Id(0x03);
    public static readonly MongoId Dorm206KeyId = Id(0x04);
    public static readonly MongoId RigItemId = Id(0x05);
    public static readonly MongoId WeaponItemId = Id(0x06);
    public static readonly MongoId SuppressorItemId = Id(0x07);
    public static readonly MongoId ScopeItemId = Id(0x08);
    public static readonly MongoId LaserItemId = Id(0x09);
    public static readonly MongoId AmmoItemId = Id(0x0a);
    public static readonly MongoId RoubleItemId = Id(0x0b);
    public static readonly MongoId DogtagItemId = Id(0x0c);
    public static readonly MongoId JacketContainerId = Id(0x0d);
    public static readonly MongoId SafeContainerId = Id(0x0e);
    public static readonly MongoId ProtoBaseId = Id(0x0f);
    public static readonly MongoId CompletableNoteNodeId = Id(0x10);
    public static readonly MongoId EncryptedCassetteItemId = Id(0x11);

    public static readonly MongoId HbRootCatId = Id(0x20);
    public static readonly MongoId HbKeysCatId = Id(0x21);
    public static readonly MongoId HbUnlocalizedCatId = Id(0x22);

    public static readonly MongoId TraderPraporId = Id(0x30);
    public static readonly MongoId TraderStorytellerId = Id(0x31);
    public static readonly MongoId SuitUsecId = Id(0x32);
    public static readonly MongoId IgnoredBearSuitId = Id(0x33);

    public static readonly MongoId QuestDebutId = Id(0x40);
    public static readonly MongoId AchievementTargetId = Id(0x41);
    public static readonly MongoId CustomizationRewardTargetId = Id(0x42);
    public static readonly MongoId StoryChapterTourId = Id(0x43);
    public static readonly MongoId StorySubQuestId = Id(0x44);
    public static readonly MongoId StoryNoteTourId = Id(0x45);

    public static readonly MongoId ConfigReferencedCustId = Id(0x50);
    public static readonly MongoId UnreferencedCustId = Id(0x51);
    public static readonly MongoId ConfigBannedItemId = Id(0x52);
    public static readonly MongoId CustomizationRootNodeId = Id(0x53);
    public static readonly MongoId CustProtoId = Id(0x54);
    public static readonly MongoId StandaloneCustShirtId = Id(0x55);

    public static readonly MongoId ShorelineBaseId = Id(0x60);
    public static readonly MongoId TerminalBaseId = Id(0x61);
    public static readonly MongoId SandboxLowBaseId = Id(0x62);
    public static readonly MongoId SandboxHighBaseId = Id(0x63);

    public static readonly MongoId HideoutAreaWorkbenchId = Id(0x70);
    public static readonly MongoId HideoutRecipeRifleId = Id(0x71);
    public static readonly MongoId HideoutScavRecipeId = Id(0x72);
    public static readonly MongoId HideoutCustomisationFloorId = Id(0x73);
    public static readonly MongoId HideoutCustomisationSlotId = Id(0x74);
    public static readonly MongoId GlobalWeaponPresetId = Id(0x75);

    private readonly string _rootDir;

    public TestSptDataBuilder()
    {
        _rootDir = Path.Combine(
            Path.GetTempPath(),
            $"spt_data_diff_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_rootDir);
    }

    public string RootDirectory => _rootDir;

    public static MongoId Id(int suffix) =>
        MongoId.Parse($"10000000000000000000{suffix:x4}");

    public string BuildDefaultDataset(bool shuffleOrderAndJitter = false)
    {
        WriteLocales();
        WriteItemsAndCustomization(shuffleOrderAndJitter);
        WriteEconomy();
        WriteConfigs();
        WriteLocations(shuffleOrderAndJitter);
        WriteTraders(shuffleOrderAndJitter);
        WriteQuests(shuffleOrderAndJitter);
        WriteHideout(shuffleOrderAndJitter);
        WriteGlobals(shuffleOrderAndJitter);
        WriteBots(shuffleOrderAndJitter);
        return _rootDir;
    }

    private static readonly string[] RegularPveModes = ["regular", "pve"];
    private static readonly string[] PveRegularModes = ["pve", "regular"];
    private static readonly string[] GameEditions = ["standard", "unheard"];

    private void WriteLocales()
    {
        var path = EnsureParent("database/locales/global/en.json");
        using var fs = File.Create(path);
        using var writer = new Utf8JsonWriter(fs, new JsonWriterOptions { Indented = true });
        writer.WriteStartObject();
        // Write duplicate key directly to exercise last-write-wins + case-only collisions
        writer.WriteString($"{Dorm206KeyId} Name", "Stale Overwritten Name");
        writer.WriteString($"{Dorm206KeyId} Name", "Dorm room 206 key");
        writer.WriteString($"{Dorm206KeyId} ShortName", "Dorm 206");
        writer.WriteString($"{KeyNodeId} Name", "Keys");
        writer.WriteString($"{MechKeyNodeId} Name", "Mechanical keys");
        writer.WriteString($"{RigItemId} Name", "Tactical Rig");
        writer.WriteString($"{WeaponItemId} Name", "Custom Rifle");
        writer.WriteString($"{AmmoItemId} Name", "5.45x39mm BP gs");
        writer.WriteString($"{CompletableNoteNodeId} Name", "Completable Notes");
        writer.WriteString($"{EncryptedCassetteItemId} Name", "Encrypted Cassette");
        writer.WriteString($"{EncryptedCassetteItemId} ShortName", "Cassette");
        writer.WriteString($"{TraderPraporId} Nickname", "Prapor");
        writer.WriteString($"{ShorelineBaseId} Name", "Shoreline");
        writer.WriteString($"{TerminalBaseId} Name", "Terminal");
        writer.WriteString($"{SandboxLowBaseId} Name", "Ground Zero");
        writer.WriteString($"{SandboxHighBaseId} Name", "Ground Zero");
        writer.WriteString("quest_debut_name_key", "Debut");
        writer.WriteString($"{QuestDebutId} Name", "Debut Upper");
        writer.WriteString($"{QuestDebutId} name", "Debut Lower");
        writer.WriteString($"{StoryChapterTourId} name", "Tour");
        writer.WriteString(HbRootCatId.Value, "Gear");
        writer.WriteString(HbKeysCatId.Value, "Keys Handbook");
        writer.WriteString($"{SuitUsecId} Name", "USEC Woodland");
        writer.WriteString($"{IgnoredBearSuitId} Name", "Ignored Bear Suit");
        writer.WriteString($"{AchievementTargetId} name", "First Steps");
        writer.WriteString($"{CustomizationRewardTargetId} Name", " Camo Trousers ");
        writer.WriteString($"{ConfigReferencedCustId} Name", "Config Referenced Jacket");
        writer.WriteString($"{UnreferencedCustId} Name", "Unreferenced Customization");
        writer.WriteString($"{StandaloneCustShirtId} Name", "BEAR Summer Field");
        writer.WriteString($"{StandaloneCustShirtId} ShortName", "Summer Field");
        writer.WriteString($"{ConfigBannedItemId} Name", "Banned Config Item");
        writer.WriteString("Laboratory", "The Lab Upper");
        writer.WriteString("laboratory", "The Lab Lower");
        writer.WriteString("Arena/Widgets/Header", "Widget Upper");
        writer.WriteString("arena/widgets/header", "Widget Lower");
        writer.WriteString("hideout_area_10_name", "Workbench");
        writer.WriteString("unused_dialogue_blob", "Long unreferenced trader dialogue that must be pruned");
        writer.WriteEndObject();
    }

    private void WriteItemsAndCustomization(bool shuffle = false)
    {
        WriteJson("database/templates/items.json", new Dictionary<string, object?>
        {
            [RootNodeId.Value] = new
            {
                _id = RootNodeId.Value,
                _name = "Item",
                _parent = "",
                _type = "Node",
                _props = new { },
            },
            [KeyNodeId.Value] = new
            {
                _id = KeyNodeId.Value,
                _name = "Key",
                _parent = RootNodeId.Value,
                _type = "Node",
                _props = new { },
            },
            [MechKeyNodeId.Value] = new
            {
                _id = MechKeyNodeId.Value,
                _name = "KeyMechanical",
                _parent = KeyNodeId.Value,
                _type = "Node",
                _props = new { },
            },
            [Dorm206KeyId.Value] = new
            {
                _id = Dorm206KeyId.Value,
                _name = "key_dorm_206",
                _parent = MechKeyNodeId.Value,
                _type = "Item",
                _proto = ProtoBaseId.Value,
                _props = new Dictionary<string, object?>
                {
                    ["ZebraProp"] = 1,
                    ["AlphaProp"] = "first",
                    ["Width"] = 1,
                    ["Height"] = 1,
                    ["QuestItem"] = false,
                    ["RarityPvE"] = "Common",
                    ["MaximumNumberOfUsage"] = 40,
                    ["CanSellOnRagfair"] = true,
                    ["CanRequireOnRagfair"] = true,
                },
            },
            [RigItemId.Value] = new
            {
                _id = RigItemId.Value,
                _name = "rig_multi_grid",
                _parent = RootNodeId.Value,
                _type = "Item",
                _props = new
                {
                    Width = 3,
                    Height = 4,
                    CanSellOnRagfair = false,
                    CanRequireOnRagfair = false,
                    Grids = new object[]
                    {
                        new
                        {
                            _name = "1",
                            _id = Id(0x90).Value,
                            _parent = RigItemId.Value,
                            _props = new
                            {
                                cellsH = 1,
                                cellsV = 2,
                                maxCount = 0,
                                maxWeight = 15,
                                filters = new[]
                                {
                                    new
                                    {
                                        Filter = new[] { AmmoItemId.Value, AmmoItemId.Value, Dorm206KeyId.Value },
                                    },
                                },
                            },
                        },
                        new
                        {
                            _name = "2",
                            _id = Id(0x91).Value,
                            _parent = RigItemId.Value,
                            _props = new
                            {
                                cellsH = 2,
                                cellsV = 2,
                                maxCount = 4,
                                maxWeight = 25.5,
                            },
                        },
                    },
                },
            },
            [WeaponItemId.Value] = new
            {
                _id = WeaponItemId.Value,
                _name = "weapon_custom_rifle",
                _parent = RootNodeId.Value,
                _type = "Item",
                _props = new { Width = 4, Height = 2 },
            },
            [SuppressorItemId.Value] = new
            {
                _id = SuppressorItemId.Value,
                _name = "mod_suppressor",
                _parent = RootNodeId.Value,
                _type = "Item",
                _props = new { Width = 2, Height = 1 },
            },
            [ScopeItemId.Value] = new
            {
                _id = ScopeItemId.Value,
                _name = "mod_scope",
                _parent = RootNodeId.Value,
                _type = "Item",
                _props = new { Width = 2, Height = 1 },
            },
            [LaserItemId.Value] = new
            {
                _id = LaserItemId.Value,
                _name = "mod_laser",
                _parent = RootNodeId.Value,
                _type = "Item",
                _props = new { Width = 1, Height = 1 },
            },
            [AmmoItemId.Value] = new
            {
                _id = AmmoItemId.Value,
                _name = "patron_545_bp",
                _parent = RootNodeId.Value,
                _type = "Item",
                _props = new { Width = 1, Height = 1 },
            },
            [RoubleItemId.Value] = new
            {
                _id = RoubleItemId.Value,
                _name = "money_roubles",
                _parent = RootNodeId.Value,
                _type = "Item",
                _props = new { Width = 1, Height = 1 },
            },
            [DogtagItemId.Value] = new
            {
                _id = DogtagItemId.Value,
                _name = "dogtag_usec",
                _parent = RootNodeId.Value,
                _type = "Item",
                _props = new { Width = 1, Height = 1 },
            },
            [JacketContainerId.Value] = new
            {
                _id = JacketContainerId.Value,
                _name = "container_jacket",
                _parent = RootNodeId.Value,
                _type = "Item",
                _props = new { Width = 3, Height = 3 },
            },
            [SafeContainerId.Value] = new
            {
                _id = SafeContainerId.Value,
                _name = "container_safe",
                _parent = RootNodeId.Value,
                _type = "Item",
                _props = new { Width = 3, Height = 3 },
            },
            [CompletableNoteNodeId.Value] = new
            {
                _id = CompletableNoteNodeId.Value,
                _name = "CompletableNoteNode",
                _parent = RootNodeId.Value,
                _type = "Node",
                _props = new { },
            },
            [EncryptedCassetteItemId.Value] = new
            {
                _id = EncryptedCassetteItemId.Value,
                _name = "cassette_story_01",
                _parent = CompletableNoteNodeId.Value,
                _type = "Item",
                _props = new { Width = 1, Height = 1, QuestItem = true },
            },
        });

        // UnreferencedCustId stays in en.json only (absent from customization.json and configs) so orphan <id> Name pruning remains verified.
        var customizationEntries = shuffle
            ? new Dictionary<string, object?>
            {
                [StandaloneCustShirtId.Value] = new
                {
                    _id = StandaloneCustShirtId.Value,
                    _name = "cust_bear_summer",
                    _parent = CustomizationRootNodeId.Value,
                    _type = "Item",
                    _proto = CustProtoId.Value,
                    _props = new Dictionary<string, object?>
                    {
                        ["Side"] = new[] { "Bear" },
                        ["BodyPart"] = "Body",
                        ["AvailableAsDefault"] = true,
                    },
                },
                [ConfigReferencedCustId.Value] = new
                {
                    _id = ConfigReferencedCustId.Value,
                    _name = "cust_ref",
                    _parent = CustomizationRootNodeId.Value,
                    _type = "Item",
                    _props = new Dictionary<string, object?>
                    {
                        ["Side"] = new[] { "Bear", "Usec" },
                        ["BodyPart"] = "Body",
                    },
                },
                [CustomizationRootNodeId.Value] = new
                {
                    _id = CustomizationRootNodeId.Value,
                    _name = "UpperBody",
                    _parent = "",
                    _type = "Node",
                    _props = new { },
                },
            }
            : new Dictionary<string, object?>
            {
                [CustomizationRootNodeId.Value] = new
                {
                    _id = CustomizationRootNodeId.Value,
                    _name = "UpperBody",
                    _parent = "",
                    _type = "Node",
                    _props = new { },
                },
                [ConfigReferencedCustId.Value] = new
                {
                    _id = ConfigReferencedCustId.Value,
                    _name = "cust_ref",
                    _parent = CustomizationRootNodeId.Value,
                    _type = "Item",
                    _props = new Dictionary<string, object?>
                    {
                        ["BodyPart"] = "Body",
                        ["Side"] = new[] { "Bear", "Usec" },
                    },
                },
                [StandaloneCustShirtId.Value] = new
                {
                    _id = StandaloneCustShirtId.Value,
                    _name = "cust_bear_summer",
                    _parent = CustomizationRootNodeId.Value,
                    _type = "Item",
                    _proto = CustProtoId.Value,
                    _props = new Dictionary<string, object?>
                    {
                        ["AvailableAsDefault"] = true,
                        ["BodyPart"] = "Body",
                        ["Side"] = new[] { "Bear" },
                    },
                },
            };

        WriteJson("database/templates/customization.json", customizationEntries);
    }

    private void WriteEconomy()
    {
        WriteJson("database/templates/handbook.json", new
        {
            Categories = new object[]
            {
                new { Id = HbRootCatId.Value, ParentId = (string?)null, Icon = "/img.png", Color = "", Order = "1" },
                new { Id = HbKeysCatId.Value, ParentId = HbRootCatId.Value, Icon = "/keys.png", Color = "", Order = "2" },
                new { Id = HbUnlocalizedCatId.Value, ParentId = HbRootCatId.Value, Icon = "/misc.png", Color = "", Order = "3" },
            },
            Items = new object[]
            {
                new { Id = Dorm206KeyId.Value, ParentId = HbKeysCatId.Value, Price = 15000 },
                new { Id = AmmoItemId.Value, ParentId = HbRootCatId.Value, Price = 650 },
            },
        });

        WriteJson("database/templates/prices.json", new Dictionary<string, object?>
        {
            [Dorm206KeyId.Value] = 28500,
            [AmmoItemId.Value] = 1200,
        });
    }

    private void WriteConfigs()
    {
        WriteJson("configs/item.json", new Dictionary<string, object?>
        {
            ["blacklist"] = new[] { ConfigBannedItemId.Value },
        });

        WriteJson("configs/pmc.json", new Dictionary<string, object?>
        {
            ["customOutfits"] = new Dictionary<string, object?>
            {
                [ConfigReferencedCustId.Value] = true,
            },
        });
    }

    private void WriteLocations(bool shuffle)
    {
        // 1. Stub map with Enabled: true, blank HighLevelLocationId, and omitted GlobalLootChanceModifier / GlobalLootChanceModifierPvE
        WriteJson("database/locations/terminal/base.json", new
        {
            _Id = TerminalBaseId.Value,
            Id = "Terminal",
            Name = "Terminal",
            Enabled = true,
            HighLevelLocationId = "   ",
            AccessKeys = Array.Empty<string>(),
            AccessKeysPvE = Array.Empty<string>(),
        });

        // 2. Duplicate display name pair (Ground Zero: sandbox & sandbox_high with SPT 5.0 base flags, access, BossLocationSpawn, exits, secretExits, and allExtracts.json)
        WriteJson("database/locations/sandbox/base.json", new
        {
            _Id = SandboxLowBaseId.Value,
            Id = "Sandbox",
            Name = "Sandbox",
            Enabled = true,
            RequiredPlayerLevelMin = 1,
            RequiredPlayerLevelMax = 20,
            GlobalLootChanceModifier = 0.8,
            GlobalLootChanceModifierPvE = 1.0,
            AccessKeys = Array.Empty<string>(),
            AccessKeysPvE = Array.Empty<string>(),
        });

        var sandboxHighAccess = shuffle
            ? new Dictionary<string, object?>
            {
                ["transit_PVE"] = new Dictionary<string, object?>(),
                ["menu_PVE"] = new Dictionary<string, object?>
                {
                    [RoubleItemId.Value] = new { count = 10000 },
                    [Dorm206KeyId.Value] = new { count = 1 },
                },
            }
            : new Dictionary<string, object?>
            {
                ["menu_PVE"] = new Dictionary<string, object?>
                {
                    [Dorm206KeyId.Value] = new { count = 1 },
                    [RoubleItemId.Value] = new { count = 10000 },
                },
                ["transit_PVE"] = new Dictionary<string, object?>(),
            };

        var gzBossKolontay = new
        {
            BossName = "bossKolontay",
            BossChance = 25,
            BossDifficult = "normal",
            BossEscortType = "followerKolontayAssault",
            BossEscortDifficult = "normal",
            BossEscortAmount = "0",
            BossZone = "ZoneSandbox",
            Time = -1,
            Delay = 0,
            ForceSpawn = false,
            IgnoreMaxBots = true,
            RandomTimeSpawn = false,
            DependKarma = false,
            DependKarmaPVE = false,
            TriggerId = "",
            TriggerName = "",
            spawnMode = shuffle ? PveRegularModes : RegularPveModes,
            Supports = shuffle
                ? new object[]
                {
                    new { BossEscortType = "followerKolontaySecurity", BossEscortDifficult = new[] { "hard", "normal" }, BossEscortAmount = "2" },
                    new { BossEscortType = "followerKolontayAssault", BossEscortDifficult = new[] { "normal" }, BossEscortAmount = "1,2" },
                }
                : new object[]
                {
                    new { BossEscortType = "followerKolontayAssault", BossEscortDifficult = new[] { "normal" }, BossEscortAmount = "1,2" },
                    new { BossEscortType = "followerKolontaySecurity", BossEscortDifficult = new[] { "normal", "hard" }, BossEscortAmount = "2" },
                },
        };
        var gzBossPmc = new
        {
            BossName = "pmcBEAR",
            BossChance = 100,
            BossDifficult = "normal",
            BossEscortType = "pmcBEAR",
            BossEscortDifficult = "normal",
            BossEscortAmount = "1,2",
            BossZone = "ZoneSandbox",
            Time = 5,
            Delay = 0,
            ForceSpawn = false,
            IgnoreMaxBots = false,
            RandomTimeSpawn = true,
            DependKarma = false,
            DependKarmaPVE = false,
            TriggerId = "",
            TriggerName = "",
            spawnMode = new[] { "pve" },
            Supports = (object?)null,
        };

        var gzExitCar = new
        {
            Name = "Sandbox_VExit",
            EntryPoints = "west,east",
            Chance = 100,
            ChancePVE = 100,
            MinTime = 0,
            MaxTime = 0,
            PlayersCount = 4,
            PlayersCountPVE = 4,
            ExfiltrationTime = 60,
            ExfiltrationTimePVE = 45,
            ExfiltrationType = "SharedTimer",
            PassageRequirement = "TransferItem",
            RequirementTip = "EXFIL_Item",
            Id = RoubleItemId.Value,
            Count = 5000,
            CountPVE = 5000,
            RequiredSlot = "",
            EventAvailable = false,
        };
        var gzExitEmercom = new
        {
            Name = "Emercom_Checkpoint",
            EntryPoints = "west",
            Chance = 100,
            MinTime = 0,
            MaxTime = 0,
            PlayersCount = 0,
            ExfiltrationTime = 7,
            ExfiltrationType = "Individual",
            PassageRequirement = "None",
            RequirementTip = "",
            Id = "",
            Count = 0,
            EventAvailable = false,
        };

        var gzSecret1 = new
        {
            Name = "sandbox_secret_stairwell",
            Id = EncryptedCassetteItemId.Value,
            EligibleForPMC = true,
            EligibleForScav = false,
            ExfiltrationTime = 10,
            EventAvailable = false,
        };
        var gzSecret2 = new
        {
            Name = "sandbox_secret_service_door",
            Id = "",
            EligibleForPMC = true,
            EligibleForScav = true,
            ExfiltrationTime = 8,
            EventAvailable = false,
        };

        WriteJson("database/locations/sandbox_high/base.json", new
        {
            _Id = SandboxHighBaseId.Value,
            Id = "Sandbox_high",
            Name = "Sandbox",
            Enabled = true,
            LockedByQuest = false,
            HiddenWhenLockedByQuest = false,
            HighLevelLocationId = "sandbox",
            IsSecret = false,
            Locked = false,
            SafeLocation = false,
            DisabledForScav = false,
            Insurance = true,
            EnableCoop = true,
            EscapeTimeLimit = 35,
            EscapeTimeLimitPVE = 30,
            EscapeTimeLimitCoop = 35,
            BotMax = 18,
            BotMaxPVE = 16,
            RequiredPlayerLevelMin = 21,
            RequiredPlayerLevelMax = 100,
            GlobalLootChanceModifier = 1.1,
            GlobalLootChanceModifierPvE = 1.2,
            GlobalContainerChanceModifier = 1.05,
            ForceOfflineRaidInPVE = false,
            ForceOnlineRaidInPVE = true,
            SavageForceOfflineRaidInPVE = false,
            SavageForceOnlineRaidInPVE = false,
            AccessKeys = Array.Empty<string>(),
            AccessKeysPvE = Array.Empty<string>(),
            access = sandboxHighAccess,
            BossLocationSpawn = shuffle
                ? new object[] { gzBossPmc, gzBossKolontay }
                : new object[] { gzBossKolontay, gzBossPmc },
            exits = shuffle
                ? new object[] { gzExitCar, gzExitEmercom }
                : new object[] { gzExitEmercom, gzExitCar },
            secretExits = shuffle
                ? new object[] { gzSecret2, gzSecret1 }
                : new object[] { gzSecret1, gzSecret2 },
        });

        var gzAllExtractA = new
        {
            Name = "Sandbox_VExit",
            SPTName = "exit_pmc_vexit",
            Side = "Pmc",
            EntryPoints = "west,east",
            Chance = 100,
            ChancePVE = 100,
            MinTime = 0,
            MaxTime = 0,
            PlayersCount = 4,
            ExfiltrationTime = 60,
            ExfiltrationTimePVE = 45,
            ExfiltrationType = "SharedTimer",
            PassageRequirement = "TransferItem",
            RequirementTip = "EXFIL_Item",
            Id = RoubleItemId.Value,
            Count = 5000,
            EventAvailable = false,
        };
        var gzAllExtractB = new
        {
            Name = "Nakatani_Basement_Stairs",
            SPTName = "exit_scav_nakatani",
            Side = "Scav",
            EntryPoints = "scav_zone",
            Chance = 100,
            MinTime = 0,
            MaxTime = 0,
            PlayersCount = 0,
            ExfiltrationTime = 7,
            ExfiltrationType = "Individual",
            PassageRequirement = "None",
            RequirementTip = "",
            Id = "",
            Count = 0,
            EventAvailable = false,
        };
        WriteJson(
            "database/locations/sandbox_high/allExtracts.json",
            shuffle
                ? new object[] { gzAllExtractB, gzAllExtractA }
                : new object[] { gzAllExtractA, gzAllExtractB });

        // 3. Full Shoreline-style map exercising all location edge cases
        WriteJson("database/locations/shoreline/base.json", new
        {
            _Id = ShorelineBaseId.Value,
            Id = "Shoreline",
            Name = "Shoreline",
            Enabled = true,
            GlobalLootChanceModifier = 1.0,
            GlobalLootChanceModifierPvE = 1.15,
            AccessKeys = new[] { Dorm206KeyId.Value, Dorm206KeyId.Value },
            AccessKeysPvE = new[] { Dorm206KeyId.Value },
        });

        WriteJson("database/locations/shoreline/staticLoot.json", new Dictionary<string, object?>
        {
            [JacketContainerId.Value] = new
            {
                itemcountDistribution = new object[]
                {
                    new { count = 0, relativeProbability = 20 },
                    new { count = 1, relativeProbability = 60 },
                    new { count = 2, relativeProbability = 20 },
                },
                itemDistribution = new object[]
                {
                    new { tpl = Dorm206KeyId.Value, relativeProbability = 25 },
                    new { tpl = AmmoItemId.Value, relativeProbability = 75 },
                },
            },
        });

        WriteJson("database/locations/shoreline/staticAmmo.json", new Dictionary<string, object?>
        {
            ["Caliber545x39"] = new object[]
            {
                new { tpl = AmmoItemId.Value, relativeProbability = 100 },
            },
        });

        // Loose loot:
        // - sp1: IsAlwaysSpawn=true with empirical probability jitter (0.21 vs 0.89 -> both effectiveProb=1.0),
        //   AND two presets of WeaponItemId in the same spawnpoint (testing per-spawnpoint SpawnpointCount/AlwaysSpawnCount dedup!)
        //   plus multi-depth child attachments + float 15.0 StackObjectsCount
        // - sp2 & sp3: duplicate (Template.Id, LocationId) like Shoreline key_328R, one using fallback _id when composedKey omitted,
        //   and string "20" StackObjectsCount on AmmoItemId
        // - spZero: sumRelProb <= 0 guard
        var sp1 = new
        {
            locationId = "(1.0, 2.0, 3.0)",
            probability = shuffle ? 0.89 : 0.21,
            template = new
            {
                Id = "always_weapon_rack",
                IsContainer = false,
                IsAlwaysSpawn = true,
                Items = new object[]
                {
                    new { composedKey = "preset_a", _id = Id(0xa1).Value, _tpl = WeaponItemId.Value, upd = new { StackObjectsCount = 1.0 } },
                    new { _id = Id(0xa2).Value, _tpl = ScopeItemId.Value, parentId = Id(0xa1).Value, slotId = "mod_scope" },
                    new { _id = Id(0xa3).Value, _tpl = LaserItemId.Value, parentId = Id(0xa2).Value, slotId = "mod_tactical" },
                    new { composedKey = "preset_b", _id = Id(0xa4).Value, _tpl = WeaponItemId.Value },
                    new { _id = Id(0xa5).Value, _tpl = SuppressorItemId.Value, parentId = Id(0xa4).Value, slotId = "mod_muzzle" },
                },
            },
            itemDistribution = shuffle
                ? new object[]
                {
                    new { composedKey = new { key = "preset_b" }, relativeProbability = 30 },
                    new { composedKey = new { key = "preset_a" }, relativeProbability = 70 },
                }
                : new object[]
                {
                    new { composedKey = new { key = "preset_a" }, relativeProbability = 70 },
                    new { composedKey = new { key = "preset_b" }, relativeProbability = 30 },
                },
        };

        var sp2 = new
        {
            locationId = "(10, 20, 30)",
            probability = 0.25,
            template = new
            {
                Id = "key_328R",
                IsContainer = false,
                IsAlwaysSpawn = false,
                Items = new object[]
                {
                    new { composedKey = "k_spot_1", _id = Id(0xb1).Value, _tpl = Dorm206KeyId.Value },
                    new { composedKey = "ammo_str_spot", _id = Id(0xb2).Value, _tpl = AmmoItemId.Value, upd = new { StackObjectsCount = "20" } },
                },
            },
            itemDistribution = new object[]
            {
                new { composedKey = new { key = "k_spot_1" }, relativeProbability = 40 },
                new { composedKey = new { key = "ammo_str_spot" }, relativeProbability = 60 },
            },
        };

        var sp3 = new
        {
            locationId = "(10, 20, 30)",
            probability = 0.50,
            template = new
            {
                Id = "key_328R",
                IsContainer = false,
                IsAlwaysSpawn = false,
                Items = new object[]
                {
                    // Omitted composedKey -> must join via _id!
                    new { _id = Id(0xb3).Value, _tpl = Dorm206KeyId.Value, upd = new { StackObjectsCount = 1.0 } },
                    new { composedKey = "ammo_flt_spot", _id = Id(0xb4).Value, _tpl = AmmoItemId.Value, upd = new { StackObjectsCount = 30.0 } },
                },
            },
            itemDistribution = new object[]
            {
                new { composedKey = new { key = Id(0xb3).Value }, relativeProbability = 50 },
                new { composedKey = new { key = "ammo_flt_spot" }, relativeProbability = 50 },
            },
        };

        var spZero = new
        {
            locationId = "(0, 0, 0)",
            probability = 0.50,
            template = new
            {
                Id = "zero_weight_spot",
                IsContainer = false,
                IsAlwaysSpawn = false,
                Items = new object[]
                {
                    new { composedKey = "zero_k", _id = Id(0xb5).Value, _tpl = Dorm206KeyId.Value },
                },
            },
            itemDistribution = new object[]
            {
                new { composedKey = new { key = "zero_k" }, relativeProbability = 0 },
            },
        };

        var spawnpoints = shuffle
            ? new object[] { sp3, spZero, sp1, sp2 }
            : new object[] { sp1, sp2, sp3, spZero };

        var forced1 = new
        {
            locationId = "forced_1",
            probability = shuffle ? 0.42 : 0.95,
            template = new
            {
                Id = "forced_key_quest",
                IsAlwaysSpawn = true,
                Items = new object[]
                {
                    new { _id = Id(0xc1).Value, _tpl = Dorm206KeyId.Value, upd = new { StackObjectsCount = "2" } },
                },
            },
        };

        var forced2 = new
        {
            locationId = "forced_2",
            probability = 0.5,
            template = new
            {
                Id = "forced_ammo",
                IsAlwaysSpawn = false,
                Items = new object[]
                {
                    new { _id = Id(0xc2).Value, _tpl = AmmoItemId.Value, upd = new { StackObjectsCount = 15.0 } },
                },
            },
        };

        WriteJson("database/locations/shoreline/looseLoot.json", new
        {
            spawnpoints,
            spawnpointsForced = shuffle ? new object[] { forced2, forced1 } : new object[] { forced1, forced2 },
        });

        // staticContainers.json:
        // - flat top-level Items[] on staticWeapons (NO .template wrapper!)
        // - IsAlwaysSpawn jitter on staticContainers
        // - staticForced linked to container template.Id -> ContainerTpl
        var containerAlways = new
        {
            probability = shuffle ? 0.33 : 0.77,
            template = new
            {
                Id = "shoreline_jacket_always_1",
                IsContainer = true,
                IsAlwaysSpawn = true,
                Items = new object[]
                {
                    new { _id = Id(0xd1).Value, _tpl = JacketContainerId.Value },
                },
            },
        };
        var containerProb = new
        {
            probability = 0.6,
            template = new
            {
                Id = "shoreline_safe_prob_1",
                IsContainer = true,
                IsAlwaysSpawn = false,
                Items = new object[]
                {
                    new { _id = Id(0xd2).Value, _tpl = SafeContainerId.Value },
                },
            },
        };

        WriteJson("database/locations/shoreline/staticContainers.json", new
        {
            staticWeapons = new object[]
            {
                new
                {
                    Id = "mounted_gun_1",
                    IsContainer = false,
                    IsAlwaysSpawn = true,
                    Items = new object[]
                    {
                        new
                        {
                            _id = Id(0xd3).Value,
                            _tpl = WeaponItemId.Value,
                            upd = new { FireMode = new { FireMode = "fullauto" } },
                        },
                        new
                        {
                            _id = Id(0xd4).Value,
                            _tpl = SuppressorItemId.Value,
                            parentId = Id(0xd3).Value,
                            slotId = "mod_muzzle",
                        },
                        new
                        {
                            _id = Id(0xd5).Value,
                            _tpl = AmmoItemId.Value,
                            parentId = Id(0xd4).Value,
                            slotId = "patron_in_weapon",
                            upd = new { StackObjectsCount = 30 },
                        },
                    },
                },
            },
            staticContainers = shuffle
                ? new object[] { containerProb, containerAlways }
                : new object[] { containerAlways, containerProb },
            staticForced = new object[]
            {
                new { containerId = "shoreline_jacket_always_1", itemTpl = Dorm206KeyId.Value },
            },
        });
    }

    private void WriteTraders(bool regenerateEphemeralIds)
    {
        // Trader 1: Prapor-like with suits.json, ignored bearsuits/usecsuits, questassort.json,
        // deep 3-level offer attachments, duplicate offers, orphaned loyal_level_items, string numbers, items_sell: []
        var praporDir = $"database/traders/{TraderPraporId}";
        WriteJson($"{praporDir}/base.json", new
        {
            _id = TraderPraporId.Value,
            nickname = "PraporInternal",
            currency = "RUB",
            availableInRaid = false,
            isAvailableInPVE = true,
            unlockedByDefault = true,
            nextResupply = regenerateEphemeralIds ? 999999 : 111111,
            items_sell = regenerateEphemeralIds ? (object)new { } : Array.Empty<object>(),
            items_buy = new
            {
                category = new[] { KeyNodeId.Value, RootNodeId.Value, KeyNodeId.Value },
                id_list = new[] { Dorm206KeyId.Value },
            },
            items_buy_prohibited = new
            {
                category = Array.Empty<string>(),
                id_list = new[] { ConfigBannedItemId.Value },
            },
            loyaltyLevels = new object[]
            {
                new
                {
                    minLevel = 1,
                    minSalesSum = 0,
                    minStanding = 0.0,
                    buy_price_coef = 50,
                    exchange_price_coef = 0,
                    heal_price_coef = 0,
                    insurance_price_coef = "17",
                    repair_price_coef = 10,
                },
            },
            insurance = new
            {
                availability = true,
                min_payment = 0,
                min_return_hour = 24,
                max_return_hour = 36,
                max_storage_time = 72,
                excluded_category = new[] { KeyNodeId.Value, KeyNodeId.Value },
            },
            repair = new
            {
                availability = true,
                currency = "RUB",
                currency_coefficient = 1,
                quality = "0.7",
                price_rate = 0,
                excluded_category = new[] { MechKeyNodeId.Value },
                excluded_id_list = Array.Empty<string>(),
            },
        });

        var offer1Root = regenerateEphemeralIds ? Id(0x101).Value : Id(0x201).Value;
        var offer1Scope = regenerateEphemeralIds ? Id(0x102).Value : Id(0x202).Value;
        var offer1Laser = regenerateEphemeralIds ? Id(0x103).Value : Id(0x203).Value;
        var dupOfferA = regenerateEphemeralIds ? Id(0x104).Value : Id(0x204).Value;
        var dupOfferB = regenerateEphemeralIds ? Id(0x105).Value : Id(0x205).Value;
        var orphanId = Id(0x2ff).Value;

        WriteJson($"{praporDir}/assort.json", new
        {
            items = new object[]
            {
                new
                {
                    _id = offer1Root,
                    _tpl = WeaponItemId.Value,
                    parentId = "hideout",
                    slotId = "hideout",
                    upd = new
                    {
                        UnlimitedCount = false,
                        StackObjectsCount = 5,
                        BuyRestrictionMax = 2,
                        BuyRestrictionCurrent = regenerateEphemeralIds ? 2 : 0,
                        FireMode = new { FireMode = "single" },
                        Foldable = new { Folded = false },
                        Repairable = new { Durability = 100, MaxDurability = 100 },
                    },
                },
                new
                {
                    _id = offer1Scope,
                    _tpl = ScopeItemId.Value,
                    parentId = offer1Root,
                    slotId = "mod_scope",
                },
                new
                {
                    _id = offer1Laser,
                    _tpl = LaserItemId.Value,
                    parentId = offer1Scope,
                    slotId = "mod_tactical",
                    upd = new { Foldable = new { Folded = true } },
                },
                // Duplicate Jaeger-style offers of the same key
                new
                {
                    _id = dupOfferA,
                    _tpl = Dorm206KeyId.Value,
                    parentId = "hideout",
                    slotId = "hideout",
                    upd = new { UnlimitedCount = true, StackObjectsCount = 999 },
                },
                new
                {
                    _id = dupOfferB,
                    _tpl = Dorm206KeyId.Value,
                    parentId = "hideout",
                    slotId = "hideout",
                    upd = new { UnlimitedCount = true, StackObjectsCount = 999 },
                },
            },
            barter_scheme = new Dictionary<string, object?>
            {
                [offer1Root] = new object[]
                {
                    new object[]
                    {
                        new { count = 2.0, _tpl = DogtagItemId.Value, level = 15, side = "Usec", onlyFunctional = true },
                        new { count = 45000.0, _tpl = RoubleItemId.Value },
                    },
                },
                [dupOfferA] = new object[]
                {
                    new object[] { new { count = 15000, _tpl = RoubleItemId.Value } },
                },
                [dupOfferB] = new object[]
                {
                    new object[] { new { count = 15000, _tpl = RoubleItemId.Value } },
                },
            },
            loyal_level_items = new Dictionary<string, object?>
            {
                [offer1Root] = 2,
                [offer1Laser] = 3,
                [dupOfferA] = 1,
                [dupOfferB] = 1,
                [orphanId] = 4, // Orphaned loyal_level_items key absent from assort.items!
            },
        });

        WriteJson($"{praporDir}/questassort.json", new
        {
            started = new Dictionary<string, string>(),
            success = new Dictionary<string, string>
            {
                [offer1Root] = QuestDebutId.Value,
            },
            fail = new Dictionary<string, string>(),
        });

        WriteJson($"{praporDir}/suits.json", new object[]
        {
            new
            {
                _id = "suit_offer_1",
                tid = TraderPraporId.Value,
                suiteId = SuitUsecId.Value,
                isActive = true,
                isHiddenInPVE = false,
                externalObtain = false,
                internalObtain = true,
                requirements = new
                {
                    loyaltyLevel = 2,
                    profileLevel = 15,
                    standing = 0.2,
                    questRequirements = new[] { QuestDebutId.Value },
                    achievementRequirements = new[] { AchievementTargetId.Value },
                    skillRequirements = Array.Empty<object>(),
                    itemRequirements = new object[]
                    {
                        new { count = 50000, _tpl = RoubleItemId.Value, onlyFunctional = true },
                    },
                },
            },
        });

        // Duplicate bearsuits.json / usecsuits.json must be skipped!
        WriteJson($"{praporDir}/bearsuits.json", new object[]
        {
            new { _id = "ignored_bear", tid = TraderPraporId.Value, suiteId = IgnoredBearSuitId.Value, isActive = true },
        });
        WriteJson($"{praporDir}/usecsuits.json", new object[]
        {
            new { _id = "ignored_usec", tid = TraderPraporId.Value, suiteId = IgnoredBearSuitId.Value, isActive = true },
        });

        // Trader 2: Storyteller/Lightkeeper-like missing from en.json Nickname AND missing questassort.json, with services.json
        var stDir = $"database/traders/{TraderStorytellerId}";
        WriteJson($"{stDir}/base.json", new
        {
            _id = TraderStorytellerId.Value,
            nickname = "Storyteller",
            currency = "USD",
            availableInRaid = true,
            isAvailableInPVE = false,
            unlockedByDefault = false,
            items_sell = new { },
            items_buy = new { category = Array.Empty<string>(), id_list = Array.Empty<string>() },
            items_buy_prohibited = new { category = Array.Empty<string>(), id_list = Array.Empty<string>() },
            loyaltyLevels = Array.Empty<object>(),
            repair = new
            {
                availability = false,
                currency = "USD",
                currency_coefficient = 1.5,
                quality = "1.2",
                price_rate = 0,
                excluded_category = Array.Empty<string>(),
                excluded_id_list = Array.Empty<string>(),
            },
        });
        WriteJson($"{stDir}/assort.json", new
        {
            items = Array.Empty<object>(),
            barter_scheme = new { },
            loyal_level_items = new { },
        });
        WriteJson($"{stDir}/services.json", new object[]
        {
            new
            {
                serviceType = "CultistsAid",
                itemsToPay = new Dictionary<string, int> { [RoubleItemId.Value] = 100000 },
                itemsToReceive = new[] { Dorm206KeyId.Value },
                requirements = new { completedQuests = new[] { QuestDebutId.Value } },
            },
        });
    }

    private void WriteQuests(bool regenerateRewardIds)
    {
        var rewItemRoot1 = regenerateRewardIds ? Id(0x701).Value : Id(0x801).Value;
        var rewItemRoot2 = regenerateRewardIds ? Id(0x702).Value : Id(0x802).Value;
        var rewSchemeRoot = regenerateRewardIds ? Id(0x703).Value : Id(0x803).Value;
        var rewSchemeChild = regenerateRewardIds ? Id(0x704).Value : Id(0x804).Value;

        var rewExp = new Dictionary<string, object?>
        {
            ["id"] = regenerateRewardIds ? Id(0x710).Value : Id(0x810).Value,
            ["index"] = regenerateRewardIds ? 3 : 0,
            ["type"] = "Experience",
            ["value"] = "5000",
            ["unknown"] = false,
            ["isHidden"] = false,
            ["gameMode"] = RegularPveModes,
            ["availableInGameEditions"] = GameEditions,
        };

        var rewMultiRootItem = new Dictionary<string, object?>
        {
            ["id"] = regenerateRewardIds ? Id(0x711).Value : Id(0x811).Value,
            ["index"] = regenerateRewardIds ? 0 : 1,
            ["type"] = "Item",
            ["target"] = rewItemRoot2,
            ["value"] = 100000,
            ["findInRaid"] = true,
            ["isEncoded"] = false,
            ["unknown"] = true,
            ["isHidden"] = false,
            ["message"] = "reward_msg_key",
            ["illustrationConfig"] = new { image = "/reward.png", isBigImage = true },
            ["items"] = new object[]
            {
                new { _id = rewItemRoot1, _tpl = RoubleItemId.Value, upd = new { StackObjectsCount = 50000, SpawnedInSession = true } },
                new { _id = rewItemRoot2, _tpl = RoubleItemId.Value, upd = new { StackObjectsCount = 50000, SpawnedInSession = true } },
            },
        };

        var rewProdScheme = new Dictionary<string, object?>
        {
            ["id"] = regenerateRewardIds ? Id(0x712).Value : Id(0x812).Value,
            ["index"] = 2,
            ["type"] = "ProductionScheme",
            ["traderId"] = 2, // Integer traderId (e.g. Workbench area ID)
            ["loyaltyLevel"] = 1,
            ["target"] = rewSchemeRoot,
            ["items"] = new object[]
            {
                new
                {
                    _id = rewSchemeRoot,
                    _tpl = WeaponItemId.Value,
                    upd = new
                    {
                        FireMode = new { FireMode = "fullauto" },
                        Foldable = new { Folded = true },
                        Repairable = new { Durability = 95, MaxDurability = 100 },
                    },
                },
                new
                {
                    _id = rewSchemeChild,
                    _tpl = SuppressorItemId.Value,
                    parentId = rewSchemeRoot,
                    slotId = "mod_muzzle",
                },
            },
        };

        var rewAchievement = new Dictionary<string, object?>
        {
            ["id"] = regenerateRewardIds ? Id(0x713).Value : Id(0x813).Value,
            ["type"] = "Achievement",
            ["target"] = AchievementTargetId.Value,
        };

        var rewCustomization = new Dictionary<string, object?>
        {
            ["id"] = regenerateRewardIds ? Id(0x714).Value : Id(0x814).Value,
            ["type"] = "CustomizationDirect",
            ["traderId"] = TraderPraporId.Value,
            ["target"] = CustomizationRewardTargetId.Value,
        };

        var successRewards = regenerateRewardIds
            ? new object[] { rewCustomization, rewProdScheme, rewAchievement, rewMultiRootItem, rewExp }
            : new object[] { rewExp, rewMultiRootItem, rewProdScheme, rewAchievement, rewCustomization };

        var storyFinishCond1 = Id(0xef01).Value;
        var storyFinishCond2 = Id(0xef02).Value;
        var storyAutoStartCond = Id(0xef03).Value;

        var storyEnLocale = regenerateRewardIds
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [$"{StorySubQuestId} description"] = "Story sub-quest description that must not bloat snapshot locales",
                [storyFinishCond2] = "Transmit signal from Terminal",
                [storyFinishCond1] = "Locate the signal tower on Shoreline",
                [$"{StorySubQuestId} name"] = "",
                [storyAutoStartCond] = "Listen to the encrypted cassette",
            }
            : new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [$"{StorySubQuestId} name"] = "",
                [storyFinishCond1] = "Locate the signal tower on Shoreline",
                [storyFinishCond2] = "Transmit signal from Terminal",
                [storyAutoStartCond] = "Listen to the encrypted cassette",
                [$"{StorySubQuestId} description"] = "Story sub-quest description that must not bloat snapshot locales",
            };

        var storyLocalization = new Dictionary<string, object?>();
        var langCodes = regenerateRewardIds
            ? new[] { "ru", "jp", "fr", "es", "en", "de", "cz", "ch", "kr", "pl", "pt", "sk", "tr", "it", "hu", "ro", "ge", "mx", "nl", "se" }
            : new[] { "ch", "cz", "de", "en", "es", "fr", "ge", "hu", "it", "jp", "kr", "mx", "nl", "pl", "pt", "ro", "ru", "se", "sk", "tr" };
        foreach (var lang in langCodes)
        {
            storyLocalization[lang] = string.Equals(lang, "en", StringComparison.Ordinal)
                ? storyEnLocale
                : new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [$"{StorySubQuestId} name"] = $"Localized_{lang}_Name_Must_Be_Ignored",
                    [storyFinishCond1] = $"Localized_{lang}_Objective_Must_Be_Ignored",
                };
        }

        WriteJson("database/templates/mainQuests.json", new
        {
            chapters = new object[]
            {
                new { ChapterId = StoryChapterTourId.Value },
            },
        });

        WriteJson("database/templates/mainQuestNotes.json", new object[]
        {
            new
            {
                id = StoryNoteTourId.Value,
                chapterId = StoryChapterTourId.Value,
                conditionIds = regenerateRewardIds
                    ? new[] { storyFinishCond2, storyFinishCond1 }
                    : new[] { storyFinishCond1, storyFinishCond2 },
            },
        });

        WriteJson("database/templates/quests.json", new Dictionary<string, object?>
        {
            [QuestDebutId.Value] = new
            {
                _id = QuestDebutId.Value,
                QuestName = "Debut Raw",
                name = "quest_debut_name_key",
                traderId = TraderPraporId.Value,
                location = ShorelineBaseId.Value,
                type = "Elimination",
                side = "Pmc",
                restartable = false,
                instantComplete = false,
                secretQuest = false,
                gameModes = PveRegularModes,
                conditions = new
                {
                    AvailableForStart = new object[]
                    {
                        new
                        {
                            id = Id(0xe1).Value,
                            index = 0,
                            conditionType = "Level",
                            value = 2,
                            compareMethod = ">=",
                            target = (string?)null,
                        },
                    },
                    AvailableForFinish = new object[]
                    {
                        new
                        {
                            id = Id(0xe2).Value,
                            index = 0,
                            conditionType = "HandoverItem",
                            target = new[] { Dorm206KeyId.Value, AmmoItemId.Value },
                            value = 1,
                            onlyFoundInRaid = true,
                            dogtagLevel = 0,
                            visibilityConditions = new object[]
                            {
                                new
                                {
                                    id = Id(0xe3).Value,
                                    conditionType = "CompleteCondition",
                                    target = Id(0xe1).Value,
                                },
                            },
                        },
                        new
                        {
                            id = Id(0xe4).Value,
                            index = 1,
                            conditionType = "CounterCreator",
                            value = 5,
                            counter = new
                            {
                                id = Id(0xe5).Value,
                                conditions = new object[]
                                {
                                    new
                                    {
                                        id = Id(0xe6).Value,
                                        conditionType = "Kills",
                                        target = "Savage",
                                        value = "1",
                                        weapon = new[] { WeaponItemId.Value },
                                    },
                                },
                            },
                        },
                    },
                    Fail = Array.Empty<object>(),
                },
                rewards = new
                {
                    Started = Array.Empty<object>(),
                    Success = successRewards,
                    Fail = Array.Empty<object>(),
                },
            },
            [StoryChapterTourId.Value] = new
            {
                _id = StoryChapterTourId.Value,
                QuestName = "",
                name = $"{StoryChapterTourId} name",
                traderId = TraderStorytellerId.Value,
                location = "any",
                type = "Completion",
                side = "Pmc",
                restartable = false,
                instantComplete = false,
                secretQuest = false,
                isStoryQuest = true,
                notDisplayedQuest = true,
                inBufferZoneOnly = false,
                gameModes = RegularPveModes,
                conditions = new
                {
                    AvailableForStart = Array.Empty<object>(),
                    AvailableForFinish = Array.Empty<object>(),
                    Fail = Array.Empty<object>(),
                    AutoStart = Array.Empty<object>(),
                },
                rewards = new
                {
                    Started = Array.Empty<object>(),
                    Success = Array.Empty<object>(),
                    Fail = Array.Empty<object>(),
                },
            },
            [StorySubQuestId.Value] = new
            {
                _id = StorySubQuestId.Value,
                QuestName = "",
                name = $"{StorySubQuestId} name",
                traderId = TraderStorytellerId.Value,
                location = ShorelineBaseId.Value,
                type = "Exploration",
                side = "Pmc",
                restartable = false,
                instantComplete = false,
                secretQuest = false,
                isStoryQuest = true,
                notDisplayedQuest = false,
                inBufferZoneOnly = true,
                gameModes = PveRegularModes,
                notes = new
                {
                    Started = new[] { StoryNoteTourId.Value },
                    Success = Array.Empty<string>(),
                    Fail = Array.Empty<string>(),
                },
                localization = storyLocalization,
                conditions = new
                {
                    AvailableForStart = Array.Empty<object>(),
                    AvailableForFinish = regenerateRewardIds
                        ? new object[]
                        {
                            new { id = storyFinishCond2, conditionType = "VisitPlace", target = "terminal_radio_zone", value = 1 },
                            new { id = storyFinishCond1, conditionType = "VisitPlace", target = "shoreline_signal_tower", value = 1 },
                        }
                        : new object[]
                        {
                            new { id = storyFinishCond1, conditionType = "VisitPlace", target = "shoreline_signal_tower", value = 1 },
                            new { id = storyFinishCond2, conditionType = "VisitPlace", target = "terminal_radio_zone", value = 1 },
                        },
                    Fail = Array.Empty<object>(),
                    AutoStart = new object[]
                    {
                        new
                        {
                            id = storyAutoStartCond,
                            conditionType = "CompletableItem",
                            target = EncryptedCassetteItemId.Value,
                            value = 1,
                        },
                    },
                },
                rewards = new
                {
                    Started = Array.Empty<object>(),
                    Success = new object[]
                    {
                        new
                        {
                            id = regenerateRewardIds ? Id(0x720).Value : Id(0x820).Value,
                            type = "LocationUnlock",
                            target = TerminalBaseId.Value,
                        },
                        new
                        {
                            id = regenerateRewardIds ? Id(0x721).Value : Id(0x821).Value,
                            type = "TraderDialogueUnlock",
                            target = TraderStorytellerId.Value,
                        },
                    },
                    Fail = Array.Empty<object>(),
                },
            },
        });
    }

    private void WriteHideout(bool shuffle)
    {
        File.WriteAllText(
            EnsureParent("database/hideout/settings.json"),
            shuffle
                ? """{"cultistAmuletBonusPercent": 15.0, "gpuBoostRate": 0.04, "airFilterUnitFlowRate": 0.005, "generatorFuelFlowRate": 0.001, "generatorSpeedWithoutFuel": 0.05}"""
                : """{"generatorSpeedWithoutFuel": 0.05, "generatorFuelFlowRate": 0.001, "airFilterUnitFlowRate": 0.005, "gpuBoostRate": 0.04, "cultistAmuletBonusPercent": 15}""",
            new UTF8Encoding(false));

        var bonusId = shuffle ? Id(0x7901).Value : Id(0x7801).Value;
        var impId = shuffle ? Id(0x7902).Value : Id(0x7802).Value;
        var impBonusId = shuffle ? Id(0x7903).Value : Id(0x7803).Value;
        var filterArr = shuffle
            ? $"[\"{SuppressorItemId}\", \"{WeaponItemId}\", \"{SuppressorItemId}\"]"
            : $"[\"{WeaponItemId}\", \"{SuppressorItemId}\"]";

        File.WriteAllText(
            EnsureParent("database/hideout/areas.json"),
            $$"""
            [
              {
                "_id": "{{HideoutAreaWorkbenchId}}",
                "type": 10,
                "enabled": true,
                "needsFuel": true,
                "takeFromSlotLocked": false,
                "craftGivesExp": true,
                "displayLevel": true,
                "enableAreaRequirements": false,
                "parentArea": null,
                "requirements": [],
                "stages": {
                  "1": {
                    "constructionTime": {{(shuffle ? "1800.0" : "1800")}},
                    "slots": 1,
                    "autoUpgrade": false,
                    "displayInterface": true,
                    "requirements": [
                      { "type": "Item", "templateId": "{{RoubleItemId}}", "count": 25000 }
                    ],
                    "bonuses": [
                      {
                        "id": "{{bonusId}}",
                        "type": "UnlockWeaponModification",
                        "value": {{(shuffle ? "1.0" : "1")}},
                        "passive": true,
                        "production": false,
                        "visible": true,
                        "filter": {{filterArr}}
                      }
                    ],
                    "improvements": [
                      {
                        "id": "{{impId}}",
                        "improvementTime": {{(shuffle ? "120.0" : "120")}},
                        "requirements": [{ "type": "Item", "templateId": "{{RoubleItemId}}", "count": 5000 }],
                        "bonuses": [
                          {
                            "id": "{{impBonusId}}",
                            "type": "ExperienceRate",
                            "value": {{(shuffle ? "2.0" : "2")}},
                            "passive": true,
                            "production": false,
                            "visible": true
                          }
                        ]
                      }
                    ]
                  }
                }
              }
            ]
            """,
            new UTF8Encoding(false));

        var recipeReqs = shuffle
            ? $$"""
              [
                { "type": "Item", "templateId": "{{AmmoItemId}}", "count": 30 },
                { "type": "QuestComplete" },
                { "type": "Area", "areaType": 10, "requiredLevel": 1 }
              ]
              """
            : $$"""
              [
                { "type": "Area", "areaType": 10, "requiredLevel": 1 },
                { "type": "QuestComplete" },
                { "type": "Item", "templateId": "{{AmmoItemId}}", "count": 30 }
              ]
              """;

        File.WriteAllText(
            EnsureParent("database/hideout/production.json"),
            $$"""
            {
              "recipes": [
                {
                  "_id": "{{HideoutRecipeRifleId}}",
                  "areaType": 10,
                  "endProduct": "{{WeaponItemId}}",
                  "count": 1,
                  "productionTime": {{(shuffle ? "3600.0" : "3600")}},
                  "productionLimitCount": 0,
                  "continuous": false,
                  "locked": true,
                  "needFuelForAllProductionTime": false,
                  "isEncoded": false,
                  "isCodeProduction": false,
                  "requirements": {{recipeReqs}}
                }
              ],
              "scavRecipes": [
                {
                  "_id": "{{HideoutScavRecipeId}}",
                  "productionTime": {{(shuffle ? "2500.0" : "2500")}},
                  "requirements": [{ "type": "Item", "templateId": "{{RoubleItemId}}", "count": 2500 }],
                  "endProducts": {
                    "Common": { "min": 1, "max": 2 },
                    "Rare": { "min": 0, "max": 1 },
                    "Superrare": { "min": 0, "max": 0 }
                  }
                }
              ]
            }
            """,
            new UTF8Encoding(false));

        var condGlobalId = shuffle ? Id(0x7911).Value : Id(0x7811).Value;
        var condSlotId = shuffle ? Id(0x7912).Value : Id(0x7812).Value;
        File.WriteAllText(
            EnsureParent("database/hideout/customisation.json"),
            $$"""
            {
              "globals": [
                {
                  "id": "{{HideoutCustomisationFloorId}}",
                  "type": "floor",
                  "systemName": "Floor_Tile",
                  "index": 0,
                  "isEnabled": true,
                  "itemId": "{{ConfigReferencedCustId}}",
                  "conditions": [
                    { "id": "{{condGlobalId}}", "conditionType": "Block", "index": 0 }
                  ]
                }
              ],
              "slots": [
                {
                  "id": "{{HideoutCustomisationSlotId}}",
                  "type": "posterSlot",
                  "systemName": "Poster_Workbench_1",
                  "slotId": "Poster_Workbench_1",
                  "areaTypeId": 10,
                  "index": 0,
                  "isEnabled": true,
                  "conditions": [
                    { "id": "{{condSlotId}}", "conditionType": "HideoutArea", "areaType": 10, "value": {{(shuffle ? "1.0" : "1")}}, "compareMethod": ">=" }
                  ]
                }
              ]
            }
            """,
            new UTF8Encoding(false));
    }

    private void WriteGlobals(bool shuffle)
    {
        var rootInst = shuffle ? Id(0x7921).Value : Id(0x7821).Value;
        var muzzleInst = shuffle ? Id(0x7922).Value : Id(0x7822).Value;
        var scopeInst = shuffle ? Id(0x7923).Value : Id(0x7823).Value;

        var presetItems = shuffle
            ? $$"""
              [
                { "_id": "{{scopeInst}}", "_tpl": "{{ScopeItemId}}", "parentId": "{{rootInst}}", "slotId": "mod_scope" },
                { "_id": "{{rootInst}}", "_tpl": "{{WeaponItemId}}" },
                { "_id": "{{muzzleInst}}", "_tpl": "{{SuppressorItemId}}", "parentId": "{{rootInst}}", "slotId": "mod_muzzle" }
              ]
              """
            : $$"""
              [
                { "_id": "{{rootInst}}", "_tpl": "{{WeaponItemId}}" },
                { "_id": "{{muzzleInst}}", "_tpl": "{{SuppressorItemId}}", "parentId": "{{rootInst}}", "slotId": "mod_muzzle" },
                { "_id": "{{scopeInst}}", "_tpl": "{{ScopeItemId}}", "parentId": "{{rootInst}}", "slotId": "mod_scope" }
              ]
              """;

        File.WriteAllText(
            EnsureParent("database/globals.json"),
            $$"""
            {
              "config": {
                "RagFair": { "minUserLevel": {{(shuffle ? "15.0" : "15")}} },
                "RestrictionsInRaid": [
                  { "TemplateId": "{{RoubleItemId}}", "MaxInLobby": 500000, "MaxInRaid": 1000000 }
                ],
                "Mastering": [
                  {
                    "Name": "CustomRifle",
                    "Level2": 1500,
                    "Level3": 2500,
                    "Templates": ["{{WeaponItemId}}"]
                  }
                ]
              },
              "ItemPresets": {
                "{{GlobalWeaponPresetId}}": {
                  "_id": "{{GlobalWeaponPresetId}}",
                  "_type": "Preset",
                  "_changeWeaponName": false,
                  "_name": "Custom Rifle Default",
                  "_encyclopedia": "{{WeaponItemId}}",
                  "_parent": "{{rootInst}}",
                  "_items": {{presetItems}}
                }
              },
              "bot_presets": [
                { "UseThis": true, "Role": "assault", "BotDifficulty": "normal", "VisibleAngle": {{(shuffle ? "160.0" : "160")}} }
              ],
              "BotWeaponScatterings": [
                { "Name": "Rifle", "PriorityScatter1meter": 0.1, "PriorityScatter10meter": 0.05, "PriorityScatter100meter": 0.01 }
              ],
              "LocationInfection": {
                "shoreline": {{(shuffle ? "0.0" : "0")}}
              }
            }
            """,
            new UTF8Encoding(false));
    }

    private void WriteBots(bool shuffle)
    {
        File.WriteAllText(
            EnsureParent("database/bots/core.json"),
            shuffle
                ? """{"START_SECONDS_AFTER_SPAWN": 15.0, "SAVAGE_KILL_DIST": 40}"""
                : """{"SAVAGE_KILL_DIST": 40.0, "START_SECONDS_AFTER_SPAWN": 15}""",
            new UTF8Encoding(false));

        var whitelistToken = shuffle ? "{}" : "[]";
        var proceduralNoise = shuffle ? "ephemeral_procedural_b" : "ephemeral_procedural_a";
        var bodyParts = shuffle
            ? """
              [
                { "Head": { "min": 35.0, "max": 35 }, "Chest": { "min": 85, "max": 85.0 } },
                { "Head": { "min": 30, "max": 30 }, "Chest": { "min": 80, "max": 80 } }
              ]
              """
            : """
              [
                { "Head": { "min": 30, "max": 30 }, "Chest": { "min": 80, "max": 80 } },
                { "Head": { "min": 35, "max": 35 }, "Chest": { "min": 85, "max": 85 } }
              ]
              """;

        File.WriteAllText(
            EnsureParent("database/bots/types/assault.json"),
            $$"""
            {
              "appearance": { "head": { "{{proceduralNoise}}": 1 } },
              "weaponBuilds": [{ "Id": "{{proceduralNoise}}" }],
              "difficulty": { "normal": { "Core": { "VisibleAngle": {{(shuffle ? 999 : 140)}} } } },
              "health": {
                "Hydration": { "min": 100, "max": 100 },
                "Energy": { "min": 100, "max": 100 },
                "Temperature": { "min": 36, "max": 40 },
                "BodyParts": {{bodyParts}}
              },
              "experience": {
                "level": { "min": 0, "max": 1 },
                "reward": { "normal": { "min": 100, "max": 200 } },
                "useSimpleAnimator": false
              },
              "chances": {
                "equipment": { "TacticalVest": {{(shuffle ? "85.0" : "85")}} },
                "weaponMods": { "mod_muzzle": 30 },
                "equipmentMods": {}
              },
              "inventory": {
                "equipment": {
                  "TacticalVest": { "{{RigItemId}}": {{(shuffle ? "500.0" : "500")}} },
                  "FirstPrimaryWeapon": { "{{WeaponItemId}}": 1000 }
                },
                "Ammo": {
                  "Caliber545x39": { "{{AmmoItemId}}": 1000 }
                },
                "items": {
                  "Pockets": { "{{Dorm206KeyId}}": 50 }
                },
                "mods": {
                  "{{WeaponItemId}}": {
                    "mod_muzzle": ["{{SuppressorItemId}}"],
                    "mod_scope": ["{{ScopeItemId}}"]
                  }
                }
              },
              "generation": {
                "items": {
                  "grenades": { "weights": { "0": 50, "1": 10 }, "whitelist": {{whitelistToken}} },
                  "secureAmmoStacks": {
                    "FirstPrimaryWeapon": { "weights": { "10": 100 }, "whitelist": {{whitelistToken}} }
                  }
                }
              },
              "skills": {
                "Common": {
                  "BotReload": { "min": 1500, "max": 1500 }
                }
              }
            }
            """,
            new UTF8Encoding(false));
    }

    private void WriteJson<T>(string relativePath, T payload)
    {
        var fullPath = EnsureParent(relativePath);
        var json = JsonSerializer.Serialize(payload, JsonOpts);
        File.WriteAllText(fullPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private string EnsureParent(string relativePath)
    {
        var fullPath = Path.Combine(_rootDir, relativePath.Replace('/', Path.DirectorySeparatorChar));
        var dir = Path.GetDirectoryName(fullPath)!;
        Directory.CreateDirectory(dir);
        return fullPath;
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
    };

    public void Dispose()
    {
        if (Directory.Exists(_rootDir))
        {
            Directory.Delete(_rootDir, recursive: true);
        }
    }
}
