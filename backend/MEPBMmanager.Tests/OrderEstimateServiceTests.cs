using MEPBMmanager.Api.Orders;
using MEPBMmanager.Domain.Entities;
using MEPBMmanager.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace MEPBMmanager.Tests;

/// <summary>
/// Reglas de órdenes a través del servicio (sin HTTP): elegibilidad,
/// formularios, textos y claves de coste. El controlador solo delega.
/// </summary>
public class OrderEstimateServiceTests
{
    private static MepbmDbContext NewDb()
    {
        var opts = new DbContextOptionsBuilder<MepbmDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        return new MepbmDbContext(opts);
    }

    private static (Game Game, Nation Nation, Character Ch) NewWorld()
    {
        var game = new Game { Id = "g1", Name = "Test", Status = "active" };
        var nation = new Nation
        {
            Id = "n1", GameId = "g1", Name = "Test Nation", Allegiance = "neutral",
            Gold = 10000, Food = 1000, Timber = 1000, Leather = 500, Bronze = 500,
            Steel = 500, Mounts = 500, TaxRate = 30,
            Armies = new List<Army>(), Characters = new List<Character>(),
            PopulationCentres = new List<PopulationCentre>(), Navies = new List<Navy>(),
            Relations = new List<NationRelation>()
        };
        nation.PopulationCentres.Add(new PopulationCentre
        {
            Id = "pc1", NationId = "n1", Name = "Capitol", Size = "town",
            LocationHex = "10,10", IsCapital = true, Loyalty = 80
        });
        var ch = new Character
        {
            Id = "c1", NationId = "n1", Name = "Tester", Type = "commander",
            LocationHex = "10,10", CommandSkill = 20,
            Spells = new List<Spell>(), Artifacts = new List<Artifact>()
        };
        nation.Characters.Add(ch);
        game.Nations.Add(nation);
        return (game, nation, ch);
    }

    private static EstimateScope Scope(MepbmDbContext db, Game game, Nation nation, Character ch, string lang = "en")
    {
        var ctx = new EstimateCtx(game, nation, ch, ch.LocationHex,
            new Dictionary<string, System.Text.Json.JsonElement>(), lang);
        return new EstimateScope(db, ctx);
    }

    [Fact]
    public void Eligible_ArmyOrder_WithoutArmy()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        var def = Domain.Constants.OrderDefinitions.Orders.First(o => o.Code == 775);

        var (ok, reason) = svc.CheckEligible(ch, def, nation, commandsNavy: false, lang: "en");
        var (okEs, reasonEs) = svc.CheckEligible(ch, def, nation, commandsNavy: false, lang: "es");

        Assert.False(ok);
        Assert.Equal("Not in an army", reason);
        Assert.False(okEs);
        Assert.Equal("Fuera del ejército", reasonEs);
    }

    [Fact]
    public void Eligible_NavyOrder_WithoutNavy()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        var def = Domain.Constants.OrderDefinitions.Orders.First(o => o.Code == 275);

        var (ok, reason) = svc.CheckEligible(ch, def, nation, commandsNavy: false);
        Assert.False(ok);
        Assert.Equal("No navy available", reason);
    }

    [Fact]
    public void Eligible_DeadCharacter_CannotAct()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.IsDead = true;
        var def = Domain.Constants.OrderDefinitions.Orders.First(o => o.Code == 175);

        var (ok, reason) = svc.CheckEligible(ch, def, nation, commandsNavy: false);
        Assert.False(ok);
        Assert.Equal("Character cannot act", reason);
    }

    [Fact]
    public void RequiresFor_370_AsksMaterialAndTroopTypes()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        var fields = svc.RequiresFor(370, Scope(db, game, nation, ch).Ctx);
        var keys = fields.Select(f => f.Key).ToList();

        Assert.Contains("material", keys);
        Assert.Contains("hc", keys);
        Assert.Contains("ma", keys);
        Assert.All(fields.Where(f => f.Key == "material"), f => Assert.True(f.Required));
    }

    [Fact]
    public void RequiresFor_940LoreNationSpell_AsksNation()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.Spells.Add(new Spell { Id = "s1", CharacterId = "c1", SpellId = 404, IsKnown = true });
        var pars = new Dictionary<string, System.Text.Json.JsonElement>
        {
            ["spellId"] = System.Text.Json.JsonDocument.Parse("404").RootElement.Clone()
        };
        var ctx = new EstimateCtx(game, nation, ch, ch.LocationHex, pars, "en");

        var keys = svc.RequiresFor(940, ctx).Select(f => f.Key).ToList();

        Assert.Contains("spellId", keys);
        Assert.Contains("nationId", keys);
    }

    [Fact]
    public void RequiresFor_UnknownCode_Empty()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        Assert.Empty(svc.RequiresFor(215, Scope(db, game, nation, ch).Ctx));
    }

    [Theory]
    [InlineData("es", "reason.no-navy-available", "Sin armada disponible")]
    [InlineData("en", "reason.no-navy-available", "No navy available")]
    [InlineData("fr", "reason.no-navy-available", "No navy available")]
    public void OrderTexts_Get_Language(string lang, string key, string expected)
    {
        Assert.Equal(expected, OrderTexts.Get(lang, key));
    }

    [Fact]
    public void OrderTexts_Format_Interpolates()
    {
        Assert.Equal("No bridge at 10,11",
            OrderTexts.Format("en", "err.no-bridge-at-tile-q-tile-r", 10, 11));
        Assert.Equal("Sin puente en 10,11",
            OrderTexts.Format("es", "err.no-bridge-at-tile-q-tile-r", 10, 11));
    }

    [Fact]
    public void OrderTexts_MissingKey_FallsBackToKey()
    {
        Assert.Equal("err.nope", OrderTexts.Get("en", "err.nope"));
    }

    [Theory]
    [InlineData("es", "gold", "oro")]
    [InlineData("en", "gold", "gold")]
    [InlineData("es", "mounts", "monturas")]
    public void OrderTexts_CostKey(string lang, string key, string expected)
    {
        Assert.Equal(expected, OrderTexts.CostKey(lang, key));
    }

    [Fact]
    public void OrderTexts_Norm_DefaultsToEnglish()
    {
        Assert.Equal("en", OrderTexts.Norm(null));
        Assert.Equal("en", OrderTexts.Norm("fr"));
        Assert.Equal("es", OrderTexts.Norm("es"));
    }

    private static EstimateScope ValidateScope(MepbmDbContext db, Game game, Nation nation, Character ch, string jsonParams, string lang = "en")
    {
        var pars = System.Text.Json.JsonDocument.Parse(jsonParams).RootElement.EnumerateObject()
            .ToDictionary(p => p.Name, p => p.Value.Clone());
        return new EstimateScope(db, new EstimateCtx(game, nation, ch, ch.LocationHex, pars, lang));
    }

    private static List<string> Validate(OrderEstimateService svc, int code, EstimateScope scope)
    {
        svc.ValidateEstimateParams(code, scope, new List<OrderFieldSpecDto>());
        return scope.Errors;
    }

    [Fact]
    public void Validate_755_MissingCommander_NoCrashNoError()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        var errors = Validate(svc, 755, ValidateScope(db, game, nation, ch, "{}"));

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_785_MissingCommander_NoCrashNoError()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        var errors = Validate(svc, 785, ValidateScope(db, game, nation, ch, "{}"));

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_685_MissingArtifact_NoCrashNoError()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        var errors = Validate(svc, 685, ValidateScope(db, game, nation, ch, "{}"));

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_370_WithoutTroopTypes_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.ArmyId = "a1";
        nation.Armies.Add(new Army { Id = "a1", NationId = "n1", Name = "A", LocationHex = "10,10", HeavyInfantry = 10 });

        var errors = Validate(svc, 370, ValidateScope(db, game, nation, ch, """{"material":"bronze"}"""));

        Assert.Contains(errors, e => e.Contains("hc/lc/hi/li/ar/ma"));
    }

    [Fact]
    public void Validate_725_ShortName_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        var errors = Validate(svc, 725, ValidateScope(db, game, nation, ch, """{"name":"Abc"}"""));

        Assert.Single(errors);
        Assert.Contains("5-17", errors[0]);
    }

    [Fact]
    public void Validate_500_OwnNation_Rejected()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        var errors = Validate(svc, 500, ValidateScope(db, game, nation, ch, """{"targetId":"c1"}"""));

        Assert.Contains(errors, e => e.Contains("double agent"));
    }

    [Fact]
    public void Validate_948_WithoutGold_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        nation.Gold = 100;

        var errors = Validate(svc, 948, ValidateScope(db, game, nation, ch, """{"resource":"timber","amount":100}"""));

        Assert.Contains(errors, e => e.Contains("Insufficient gold: need 500"));
    }

    [Fact]
    public void Validate_948_WithGold_NoError()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        nation.Gold = 10000;

        var errors = Validate(svc, 948, ValidateScope(db, game, nation, ch, """{"resource":"timber","amount":100}"""));

        Assert.DoesNotContain(errors, e => e.Contains("Insufficient gold"));
    }

    [Fact]
    public void Validate_505_WithoutGold_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        nation.Gold = 100;
        ch.EmissarySkill = 30;

        var errors = Validate(svc, 505, ValidateScope(db, game, nation, ch, """{"amount":1000}"""));

        Assert.Contains(errors, e => e.Contains("Insufficient gold: need 1000"));
    }

    [Fact]
    public void Validate_745_WithoutGold_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        nation.Gold = 100;

        var errors = Validate(svc, 745, ValidateScope(db, game, nation, ch, """{"name":"My Company"}"""));

        Assert.Contains(errors, e => e.Contains("Insufficient gold: need 500"));
    }

    [Fact]
    public void Validate_950_WithoutGold_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        nation.Gold = 100;

        var errors = Validate(svc, 950, ValidateScope(db, game, nation, ch, "{}"));

        Assert.Contains(errors, e => e.Contains("Insufficient gold: need 25000"));
    }

    [Fact]
    public void Validate_552_WithoutGold_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        nation.Gold = 100;
        ch.LocationHex = "99,99";

        var errors = Validate(svc, 552, ValidateScope(db, game, nation, ch, "{}"));

        Assert.Contains(errors, e => e.Contains("Insufficient gold: need 4000"));
    }

    [Fact]
    public void Validate_530_WithoutResources_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        nation.Gold = 0;
        nation.Timber = 0;

        var errors = Validate(svc, 530, ValidateScope(db, game, nation, ch, "{}"));

        Assert.Contains(errors, e => e.Contains("need 1500 gold and 2500 timber"));
    }

    [Fact]
    public void Validate_460_OwnWithoutHarbour_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        var errors = Validate(svc, 460, ValidateScope(db, game, nation, ch, "{}"));

        Assert.Contains(errors, e => e.Contains("has no harbour"));
    }

    [Fact]
    public void Validate_498_OwnCentre_Rejected()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        var errors = Validate(svc, 498, ValidateScope(db, game, nation, ch, "{}"));

        Assert.Contains(errors, e => e.Contains("Cannot threaten your own centre"));
    }

    [Fact]
    public void Validate_340_NoFriendlyPC_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.ArmyId = "a1";
        ch.LocationHex = "99,99";
        nation.Armies.Add(new Army { Id = "a1", NationId = "n1", Name = "A", LocationHex = "99,99" });

        var errors = Validate(svc, 340, ValidateScope(db, game, nation, ch, """{"amount":10}"""));

        Assert.Contains(errors, e => e.Contains("non-hidden, non-sieged"));
    }

    [Fact]
    public void Validate_425_MissingTroopType_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.ArmyId = "a1";
        nation.Armies.Add(new Army { Id = "a1", NationId = "n1", Name = "A", LocationHex = "10,10", HeavyInfantry = 10 });

        var errors = Validate(svc, 425, ValidateScope(db, game, nation, ch, """{"hc":5}"""));

        Assert.Contains(errors, e => e.Contains("No troops retired"));
    }

    [Fact]
    public void Validate_440_AwayFromPC_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.ArmyId = "a1";
        ch.LocationHex = "99,99";
        nation.Armies.Add(new Army { Id = "a1", NationId = "n1", Name = "A", LocationHex = "99,99" });

        var errors = Validate(svc, 440, ValidateScope(db, game, nation, ch, """{"amount":5}"""));

        Assert.Contains(errors, e => e.Contains("own or friendly population centre to build war machines"));
    }

    [Fact]
    public void Validate_444_MixedTrain_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.ArmyId = "a1";
        nation.Armies.Add(new Army
        {
            Id = "a1", NationId = "n1", Name = "A", LocationHex = "10,10",
            SpareArmour = 5, SpareArmourMaterial = "steel"
        });

        var errors = Validate(svc, 444, ValidateScope(db, game, nation, ch, """{"amount":1,"material":"bronze"}"""));

        Assert.Contains(errors, e => e.Contains("cannot mix materials"));
    }

    [Fact]
    public void Validate_475_AloneWithoutPC_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.LocationHex = "99,99";
        db.HexTiles.Add(new HexTile { Id = "h1", GameId = "g1", Q = 99, R = 99, HasBridge = true });
        db.SaveChanges();

        var errors = Validate(svc, 475, ValidateScope(db, game, nation, ch, """{"hex":"99,99"}"""));

        Assert.Contains(errors, e => e.Contains("alone requires one of your population centres"));
    }

    [Fact]
    public void Validate_490_MajorRiverWithoutRoad_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.LocationHex = "99,99";
        db.HexTiles.Add(new HexTile { Id = "h1", GameId = "g1", Q = 99, R = 99, HasMajorRiver = true });
        db.SaveChanges();

        var errors = Validate(svc, 490, ValidateScope(db, game, nation, ch, """{"hex":"99,99"}"""));

        Assert.Contains(errors, e => e.Contains("requires a road"));
    }

    [Fact]
    public void Validate_494_Citadel_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        nation.PopulationCentres.First(p => p.Id == "pc1").Fortification = "citadel";

        var errors = Validate(svc, 494, ValidateScope(db, game, nation, ch, "{}"));

        Assert.Contains(errors, e => e.Contains("citadel-class fortifications"));
    }

    [Fact]
    public void Validate_494_LevelSkip_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        nation.PopulationCentres.First(p => p.Id == "pc1").Fortification = "tower";

        var errors = Validate(svc, 494, ValidateScope(db, game, nation, ch, """{"level":"3"}"""));

        Assert.Contains(errors, e => e.Contains("exactly one level"));
    }

    [Fact]
    public void Validate_285_NoEncounter_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        var errors = Validate(svc, 285, ValidateScope(db, game, nation, ch, "{}"));

        Assert.Contains(errors, e => e.Contains("No encounter to react to here"));
    }

    [Fact]
    public void Validate_500_ExistingAgent_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.EmissarySkill = 30;
        var enemy = EnemyNation("g1", "n2", "Enemy");
        enemy.Characters.Add(new Character
        {
            Id = "foe1", NationId = "n2", Name = "Foe", Type = "emissary",
            LocationHex = "10,10", EmissarySkill = 10,
            Spells = new List<Spell>(), Artifacts = new List<Artifact>()
        });
        game.Nations.Add(enemy);
        db.GameEvents.Add(new GameEvent { Id = "e1", GameId = "g1", TurnId = "t1", Type = "double_agent", Data = """{"nationId":"n2"}""" });
        db.SaveChanges();

        var errors = Validate(svc, 500, ValidateScope(db, game, nation, ch, """{"targetId":"foe1"}"""));

        Assert.Contains(errors, e => e.Contains("Already have a double agent in Enemy"));
    }

    [Fact]
    public void Validate_360_UnknownArtifact_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        var errors = Validate(svc, 360, ValidateScope(db, game, nation, ch, """{"artifactId":["nope"],"targetId":"c1"}"""));

        Assert.Contains(errors, e => e.Contains("No artifacts transferred"));
    }

    [Fact]
    public void Validate_810_UnknownDestination_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        var errors = Validate(svc, 810, ValidateScope(db, game, nation, ch, """{"destination":"999,999"}"""));

        Assert.Contains(errors, e => e.Contains("Invalid start or destination hex"));
    }

    [Fact]
    public void Validate_Number_StringRejected()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        var required = new List<OrderFieldSpecDto> { new("amount", "Amount", "number", true, 1, null) };
        var scope = ValidateScope(db, game, nation, ch, """{"product":"timber","amount":"abc"}""");
        svc.ValidateEstimateParams(310, scope, required);

        Assert.Contains(scope.Errors, e => e.Contains("must be a number"));
    }

    [Fact]
    public void Validate_330_StringSpellId_Accepted()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.Type = "mage";
        ch.MageSkill = 30;
        ch.Spells.Add(new Spell { SpellId = 506, IsKnown = true, IsLost = false, Rank = 40 });

        var foe = new Character
        {
            Id = "foe1", NationId = "n2", Name = "Enemy Mage", Type = "mage",
            LocationHex = "10,10", MageSkill = 20,
            Spells = new List<Spell>(), Artifacts = new List<Artifact>()
        };
        var enemy = EnemyNation("g1", "n2", "Enemy");
        enemy.Characters.Add(foe);
        game.Nations.Add(enemy);
        db.Games.Add(game);
        db.SaveChanges();

        var errors = Validate(svc, 330, ValidateScope(db, game, nation, ch, """{"spellId":"506","targetId":"foe1"}"""));

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_347_MissingDest_SaysTarget()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.ArmyId = "a1";
        nation.Armies.Add(new Army { Id = "a1", NationId = "n1", Name = "A", LocationHex = "10,10" });

        var errors = Validate(svc, 347, ValidateScope(db, game, nation, ch, """{"destArmyId":"nope","amount":5}"""));

        Assert.Contains(errors, e => e.Contains("Target army not found"));
    }

    [Fact]
    public void Validate_775_AtSea_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.ArmyId = "a1";
        ch.LocationHex = "99,99";
        nation.Armies.Add(new Army { Id = "a1", NationId = "n1", Name = "A", LocationHex = "99,99" });
        db.HexTiles.Add(new HexTile { Id = "h1", GameId = "g1", Q = 99, R = 99, Terrain = "water" });
        db.SaveChanges();

        var errors = Validate(svc, 775, ValidateScope(db, game, nation, ch, "{}"));

        Assert.Contains(errors, e => e.Contains("Cannot disband while at sea"));
    }

    [Fact]
    public void Validate_940_413_FarHex_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.Type = "mage";
        ch.MageSkill = 30;
        ch.Spells.Add(new Spell { SpellId = 413, IsKnown = true, IsLost = false, Rank = 40 });

        var errors = Validate(svc, 940, ValidateScope(db, game, nation, ch, """{"spellId":413,"hex":"99,99"}"""));

        Assert.Contains(errors, e => e.Contains("more than 12 hexes away"));
    }

    [Fact]
    public void Validate_940_413_HomeHex_NoError()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.Type = "mage";
        ch.MageSkill = 30;
        ch.Spells.Add(new Spell { SpellId = 413, IsKnown = true, IsLost = false, Rank = 40 });

        var errors = Validate(svc, 940, ValidateScope(db, game, nation, ch, """{"spellId":413,"hex":"10,10"}"""));

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_370_Archers_Rejected()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.ArmyId = "a1";
        nation.Armies.Add(new Army { Id = "a1", NationId = "n1", Name = "A", LocationHex = "10,10", Archers = 10 });

        var errors = Validate(svc, 370, ValidateScope(db, game, nation, ch, """{"material":"bronze","ar":5}"""));

        Assert.Contains(errors, e => e.Contains("Archers cannot have their weapons upgraded"));
    }

    [Fact]
    public void Validate_444_FriendlyPC_Accepted()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.ArmyId = "a1";
        ch.LocationHex = "99,99";
        nation.Armies.Add(new Army { Id = "a1", NationId = "n1", Name = "A", LocationHex = "99,99" });
        nation.Relations.Add(new NationRelation { Id = "r1", NationId = "n1", TargetNationId = "n2", Level = 1 });
        var friend = EnemyNation("g1", "n2", "Friend");
        friend.PopulationCentres.Add(new PopulationCentre
        {
            Id = "pc2", NationId = "n2", Name = "Haven", Size = "town",
            LocationHex = "99,99", Loyalty = 70
        });
        game.Nations.Add(friend);

        var errors = Validate(svc, 444, ValidateScope(db, game, nation, ch, """{"amount":1,"material":"bronze"}"""));

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_444_SiegedPC_ReportsIt()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.ArmyId = "a1";
        nation.Armies.Add(new Army { Id = "a1", NationId = "n1", Name = "A", LocationHex = "10,10" });
        nation.PopulationCentres.First(p => p.Id == "pc1").IsSieged = true;

        var errors = Validate(svc, 444, ValidateScope(db, game, nation, ch, """{"amount":1,"material":"bronze"}"""));

        Assert.Contains(errors, e => e.Contains("is under siege"));
    }

    [Fact]
    public void Validate_225_LostWithAccess_Accepted()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        nation.Name = "Witch-king";
        ch.Type = "mage";
        ch.MageSkill = 30;
        ch.Spells.Add(new Spell { SpellId = 244, IsKnown = true, IsLost = false, Rank = 40 });

        var errors = Validate(svc, 225, ValidateScope(db, game, nation, ch, """{"spellId":244}"""));

        Assert.Empty(errors);
    }

    [Fact]
    public void Validate_225_LostWithoutAccess_Rejected()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.Type = "mage";
        ch.MageSkill = 30;
        ch.Spells.Add(new Spell { SpellId = 244, IsKnown = true, IsLost = false, Rank = 40 });

        var errors = Validate(svc, 225, ValidateScope(db, game, nation, ch, """{"spellId":244}"""));

        Assert.Contains(errors, e => e.Contains("valid known combat spell"));
    }

    [Fact]
    public void NormalizeParams_ConvertsSpellAndLevel()
    {
        var pars = System.Text.Json.JsonDocument.Parse("""{"spellId":"506","level":"3"}""").RootElement;

        var normalized = OrderEstimateService.NormalizeParams(pars, null, null);

        Assert.NotNull(normalized);
        Assert.Equal(System.Text.Json.JsonValueKind.Number, normalized!.Value.GetProperty("spellId").ValueKind);
        Assert.Equal(506, normalized!.Value.GetProperty("spellId").GetInt32());
        Assert.Equal(3, normalized!.Value.GetProperty("level").GetInt32());
    }

    [Fact]
    public void Scope_TextNumberIdList_ReadParams()
    {
        using var db = NewDb();
        var (game, nation, ch) = NewWorld();
        var scope = ValidateScope(db, game, nation, ch, """{"a":"x","n":7,"ids":["1",2]}""");

        Assert.Equal("x", scope.Text("a"));
        Assert.Null(scope.Text("missing"));
        Assert.Equal(7, scope.Number("n"));
        Assert.Equal(0, scope.Number("missing"));
        Assert.Equal(new[] { "1", "2" }, scope.IdList("ids"));
    }

    private static Character MageCharacter(string id, string nationId, string hex, int mageSkill, string type = "mage")
    {
        return new Character
        {
            Id = id, NationId = nationId, Name = $"Mage{id}", Type = type,
            LocationHex = hex, MageSkill = mageSkill,
            Spells = new List<Spell>(), Artifacts = new List<Artifact>()
        };
    }

    private static Nation EnemyNation(string gameId, string id, string name)
    {
        return new Nation
        {
            Id = id, GameId = gameId, Name = name, Allegiance = "dark",
            Gold = 1000, Food = 500, Timber = 200, Leather = 100, Bronze = 100,
            Steel = 100, Mounts = 100, TaxRate = 30,
            Characters = new List<Character>(), Armies = new List<Army>(),
            PopulationCentres = new List<PopulationCentre>(), Navies = new List<Navy>(),
            Relations = new List<NationRelation>()
        };
    }

    [Fact]
    public void ConjuringForms_506_RequiresTargetId()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.Type = "mage";
        ch.MageSkill = 30;
        ch.Spells.Add(new Spell { SpellId = 506, IsKnown = true, IsLost = false, Rank = 40 });

        var fields = svc.RequiresFor(330, new EstimateCtx(game, nation, ch, ch.LocationHex,
            new Dictionary<string, System.Text.Json.JsonElement> { ["spellId"] = System.Text.Json.JsonSerializer.SerializeToElement(506) }, "en"));

        Assert.Contains(fields, f => f.Key == "targetId");
    }

    [Fact]
    public void ConjuringForms_508_RequiresAmount()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        nation.Name = "Riders of Rohan";
        ch.Type = "mage";
        ch.MageSkill = 30;
        ch.Spells.Add(new Spell { SpellId = 508, IsKnown = true, IsLost = false, Rank = 40 });

        var fields = svc.RequiresFor(330, new EstimateCtx(game, nation, ch, ch.LocationHex,
            new Dictionary<string, System.Text.Json.JsonElement> { ["spellId"] = System.Text.Json.JsonSerializer.SerializeToElement(508) }, "en"));

        Assert.Contains(fields, f => f.Key == "amount");
    }

    [Fact]
    public void Conjuring_506_TargetDifferentNation()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.Type = "mage";
        ch.MageSkill = 30;
        ch.LocationHex = "10,10";
        ch.Spells.Add(new Spell { SpellId = 506, IsKnown = true, IsLost = false, Rank = 40 });

        var foe = new Character
        {
            Id = "foe1", NationId = "n2", Name = "Enemy Mage", Type = "mage",
            LocationHex = "11,10", MageSkill = 20,
            Spells = new List<Spell>(), Artifacts = new List<Artifact>()
        };
        var enemy = EnemyNation("g1", "n2", "Enemy");
        enemy.Characters.Add(foe);
        game.Nations.Add(enemy);
        db.Games.Add(game);
        db.SaveChanges();

        var errors = Validate(svc, 330, ValidateScope(db, game, nation, ch, """{"spellId":506,"targetId":"foe1"}"""));

        Assert.Empty(errors);
    }

    [Fact]
    public void Conjuring_506_TargetSameNation_Rejected()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.Type = "mage";
        ch.MageSkill = 30;
        ch.Spells.Add(new Spell { SpellId = 506, IsKnown = true, IsLost = false, Rank = 40 });

        var ally = new Character
        {
            Id = "ally1", NationId = "n1", Name = "Ally", Type = "commander",
            LocationHex = "10,10", CommandSkill = 10,
            Spells = new List<Spell>(), Artifacts = new List<Artifact>()
        };
        nation.Characters.Add(ally);
        db.Games.Add(game);
        db.SaveChanges();

        var errors = Validate(svc, 330, ValidateScope(db, game, nation, ch, """{"spellId":506,"targetId":"ally1"}"""));

        Assert.Contains(errors, e => e.Contains("different nation"));
    }

    [Fact]
    public void Conjuring_506_TargetAdjacentHex()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.Type = "mage";
        ch.MageSkill = 30;
        ch.LocationHex = "10,10";
        ch.Spells.Add(new Spell { SpellId = 506, IsKnown = true, IsLost = false, Rank = 40 });

        var foe = new Character
        {
            Id = "foe1", NationId = "n2", Name = "Enemy Mage", Type = "mage",
            LocationHex = "11,10", MageSkill = 20,
            Spells = new List<Spell>(), Artifacts = new List<Artifact>()
        };
        var enemy = EnemyNation("g1", "n2", "Enemy");
        enemy.Characters.Add(foe);
        game.Nations.Add(enemy);
        db.Games.Add(game);
        db.SaveChanges();

        var errors = Validate(svc, 330, ValidateScope(db, game, nation, ch, """{"spellId":506,"targetId":"foe1"}"""));

        Assert.Empty(errors);
    }

    [Fact]
    public void Conjuring_508_AtOwnPC()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        nation.Name = "Riders of Rohan";
        ch.Type = "mage";
        ch.MageSkill = 30;
        ch.LocationHex = "10,10";
        ch.Spells.Add(new Spell { SpellId = 508, IsKnown = true, IsLost = false, Rank = 40 });
        db.Games.Add(game);
        db.SaveChanges();

        var errors = Validate(svc, 330, ValidateScope(db, game, nation, ch, """{"spellId":508,"amount":0}"""));

        Assert.Empty(errors);
    }

    [Fact]
    public void Conjuring_508_NotAtOwnPC_Rejected()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        nation.Name = "Riders of Rohan";
        ch.Type = "mage";
        ch.MageSkill = 30;
        ch.LocationHex = "99,99";
        ch.Spells.Add(new Spell { SpellId = 508, IsKnown = true, IsLost = false, Rank = 40 });
        db.Games.Add(game);
        db.SaveChanges();

        var errors = Validate(svc, 330, ValidateScope(db, game, nation, ch, """{"spellId":508,"amount":0}"""));

        Assert.Contains(errors, e => e.Contains("population centre"));
    }

    [Fact]
    public void Conjuring_510_WithoutAccess_Rejected()
    {
        // 510 es perdido sin LOST_SPELL_510 en ninguna nación: ambas caras lo
        // rechazan igual (antes validaba OK y el resolve fallaba).
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.Type = "mage";
        ch.MageSkill = 30;
        ch.LocationHex = "10,10";
        ch.Spells.Add(new Spell { SpellId = 510, IsKnown = true, IsLost = false, Rank = 40 });
        nation.Armies.Add(new Army
        {
            Id = "a1", NationId = "n1", Name = "Test Army", LocationHex = "10,10",
            Characters = new List<Character>()
        });
        db.Games.Add(game);
        db.SaveChanges();

        var errors = Validate(svc, 330, ValidateScope(db, game, nation, ch, """{"spellId":510,"amount":0}"""));

        Assert.Contains(errors, e => e.Contains("valid known conjuring spell"));
    }

    [Fact]
    public void Conjuring_512_WithArmy_DarkServantsOnly()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        nation.Name = "Witch-king";
        ch.Type = "mage";
        ch.MageSkill = 30;
        ch.LocationHex = "10,10";
        ch.Spells.Add(new Spell { SpellId = 512, IsKnown = true, IsLost = false, Rank = 40 });
        nation.Armies.Add(new Army
        {
            Id = "a1", NationId = "n1", Name = "Test Army", LocationHex = "10,10",
            Characters = new List<Character>()
        });
        db.Games.Add(game);
        db.SaveChanges();

        var errors = Validate(svc, 330, ValidateScope(db, game, nation, ch, """{"spellId":512,"amount":0}"""));

        Assert.Empty(errors);
    }

    [Fact]
    public void Conjuring_512_NotDarkServants_Rejected()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        ch.Type = "mage";
        ch.MageSkill = 30;
        ch.LocationHex = "10,10";
        ch.Spells.Add(new Spell { SpellId = 512, IsKnown = true, IsLost = false, Rank = 40 });
        nation.Armies.Add(new Army
        {
            Id = "a1", NationId = "n1", Name = "Test Army", LocationHex = "10,10",
            Characters = new List<Character>()
        });
        db.Games.Add(game);
        db.SaveChanges();

        var errors = Validate(svc, 330, ValidateScope(db, game, nation, ch, """{"spellId":512,"amount":0}"""));

        Assert.Contains(errors, e => e.Contains("Dark Servants"));
    }

    private static Nation AddFoeNation(Game game, string id = "n2", string hex = "10,10")
    {
        var foe = new Nation
        {
            Id = id, GameId = game.Id, Name = "Foe", Allegiance = "dark_servants",
            Gold = 1000, Food = 100, Armies = new List<Army>(), Characters = new List<Character>(),
            PopulationCentres = new List<PopulationCentre>(), Navies = new List<Navy>(),
            Relations = new List<NationRelation>()
        };
        foe.Characters.Add(new Character
        {
            Id = "foe1", NationId = id, Name = "Foe", Type = "commander",
            LocationHex = hex, CommandSkill = 10, Health = 100, MaxHealth = 100,
            Spells = new List<Spell>(), Artifacts = new List<Artifact>()
        });
        game.Nations.Add(foe);
        return foe;
    }

    [Fact]
    public void RequiresFor_180_ExcludesOwnNation()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        AddFoeNation(game);

        var opts = svc.RequiresFor(180, Scope(db, game, nation, ch).Ctx)
            .First(f => f.Key == "nationId").Options!;

        Assert.DoesNotContain(opts, o => o.Value == "n1");
        Assert.Contains(opts, o => o.Value == "n2");
    }

    [Fact]
    public void Validate_180_SelfNation_Rejected()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        var errors = Validate(svc, 180, ValidateScope(db, game, nation, ch, """{"nationId":"n1"}"""));

        Assert.Contains(errors, e => e.Contains("own nation"));
    }

    [Fact]
    public void Validate_210_OwnNationTarget_Rejected()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        nation.Characters.Add(new Character
        {
            Id = "ally1", NationId = "n1", Name = "Ally", Type = "commander",
            LocationHex = "10,10", Health = 100, MaxHealth = 100,
            Spells = new List<Spell>(), Artifacts = new List<Artifact>()
        });

        var errors = Validate(svc, 210, ValidateScope(db, game, nation, ch, """{"targetId":"ally1"}"""));

        Assert.Contains(errors, e => e.Contains("different nation"));
    }

    [Fact]
    public void Validate_210_DeadOrKidnappedTarget_Rejected()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        var foe = AddFoeNation(game);
        var foeChar = foe.Characters.First();
        foeChar.IsDead = true;

        var dead = Validate(svc, 210, ValidateScope(db, game, nation, ch, """{"targetId":"foe1"}"""));
        Assert.Contains(dead, e => e.Contains("dead"));

        foeChar.IsDead = false;
        foeChar.IsKidnapped = true;
        var held = Validate(svc, 210, ValidateScope(db, game, nation, ch, """{"targetId":"foe1"}"""));
        Assert.Contains(held, e => e.Contains("hostage"));
    }

    [Fact]
    public async Task Fillable_HidesOrdersWithoutTargets()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        var def = (int code) => Domain.Constants.OrderDefinitions.Orders.First(o => o.Code == code);

        // Solo, sin enemigos ni rehenes ni artefactos ni armadas.
        Assert.Equal((false, "No foreigners here"),
            await svc.CheckFillableAsync(ch, def(210), game, nation, "en"));
        Assert.Equal((false, "No hostages held"),
            await svc.CheckFillableAsync(ch, def(660), game, nation, "en"));
        Assert.Equal((false, "No companies formed"),
            await svc.CheckFillableAsync(ch, def(755), game, nation, "en"));
        Assert.Equal((false, "No artifact held"),
            await svc.CheckFillableAsync(ch, def(796), game, nation, "en"));
        Assert.Equal((false, "No spells to forget"),
            await svc.CheckFillableAsync(ch, def(700), game, nation, "en"));
        Assert.Equal((false, "No navy available"),
            await svc.CheckFillableAsync(ch, def(357), game, nation, "en"));
        Assert.Equal((false, "No uncommanded navy"),
            await svc.CheckFillableAsync(ch, def(798), game, nation, "en"));
        Assert.Equal((false, "No artifacts to steal"),
            await svc.CheckFillableAsync(ch, def(685), game, nation, "en"));

        // Con enemigo en la casilla el duelo sí se ofrece.
        AddFoeNation(game);
        Assert.Equal((true, ""),
            await svc.CheckFillableAsync(ch, def(210), game, nation, "en"));

        // Investigación disponible mientras quede algo por aprender.
        Assert.Equal((true, ""),
            await svc.CheckFillableAsync(ch, def(705), game, nation, "en"));

        // 285/290: sin encuentro ni movimiento pendiente, ocultas.
        Assert.Equal((false, "No encounters here"),
            await svc.CheckFillableAsync(ch, def(285), game, nation, "en"));
        Assert.Equal((false, "No encounters here"),
            await svc.CheckFillableAsync(ch, def(290), game, nation, "en"));

        // Con encuentro abierto en la casilla sí se ofrecen.
        db.Encounters.Add(new Encounter
        {
            Id = "enc1", GameId = "g1", LocationHex = "10,10",
            Type = "creature", Description = "A warg", IsResolved = false
        });
        await db.SaveChangesAsync();
        Assert.Equal((true, ""),
            await svc.CheckFillableAsync(ch, def(285), game, nation, "en"));
    }

    [Fact]
    public async Task Estimate_Caravan_NoAmount_NoCosts()
    {        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        db.Games.Add(game);
        await db.SaveChangesAsync();

        System.Text.Json.JsonElement Pars(string json) => System.Text.Json.JsonDocument.Parse(json).RootElement;
        dynamic BidCar(string p) => svc.EstimateAsync("g1",
            new EstimateOrderRequest("c1", 310, Pars(p), null, null, null), "en", "n1").GetAwaiter().GetResult();
        dynamic Ship(string p) => svc.EstimateAsync("g1",
            new EstimateOrderRequest("c1", 948, Pars(p), null, null, null), "en", "n1").GetAwaiter().GetResult();

        // Sin amount no se calcula nada (aunque haya capacidad y máx).
        dynamic bidEmpty = BidCar("""{"product":"steel"}""");
        Assert.Empty(bidEmpty.costs);
        Assert.True((int)bidEmpty.maxAmount > 0);
        dynamic shipEmpty = Ship("""{"resource":"timber"}""");
        Assert.Empty(shipEmpty.costs);

        // Sin precio tampoco hay cálculo en la puja.
        dynamic bidNoPrice = BidCar("""{"product":"steel","amount":100}""");
        Assert.Empty(bidNoPrice.costs);

        // Con amount y precio sí hay números.
        dynamic bidFull = BidCar("""{"product":"steel","amount":100,"price":9}""");
        Assert.True((int)((System.Collections.Generic.IDictionary<string, int>)bidFull.costs)["gold"] > 0);
        dynamic shipFull = Ship("""{"resource":"timber","amount":200}""");
        Assert.Equal(1000, (int)((System.Collections.Generic.IDictionary<string, int>)shipFull.costs)["gold"]);
    }

    [Fact]
    public void Validate_310_BelowMarket_WarnsButAllows()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        // Puja 1 con precio de mercado positivo: avisa pero no bloquea.
        var scope = ValidateScope(db, game, nation, ch, """{"product":"steel","amount":10,"price":1}""");
        svc.ValidateEstimateParams(310, scope, new List<OrderFieldSpecDto>());

        Assert.Empty(scope.Errors);
        Assert.Contains(scope.Warnings, w => w.Contains("below market price"));
    }

    [Fact]
    public void Validate_320_AboveMarket_WarnsButAllows()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        var scope = ValidateScope(db, game, nation, ch, """{"product":"steel","amount":10,"price":99999}""");
        svc.ValidateEstimateParams(320, scope, new List<OrderFieldSpecDto>());

        Assert.Empty(scope.Errors);
        Assert.Contains(scope.Warnings, w => w.Contains("above market"));
    }

    [Fact]
    public void CrossOrder_SecondMarketOrderSameProduct_Blocked()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        var scope = ValidateScope(db, game, nation, ch, """{"product":"steel","amount":10,"price":9}""");
        scope.Pending = new List<Order>
        {
            new() { Id = "o1", GameId = "g1", TurnId = "t1", NationId = "n1", CharacterId = "c1",
                Code = 310, Parameters = """{"product":"steel","amount":5,"price":9}""", Status = "pending" }
        };
        svc.CrossOrderConflicts(315, scope);
        Assert.Contains(scope.Errors, e => e.Contains("steel", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void CrossOrder_MarketOrderDifferentProduct_Allowed()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        var scope = ValidateScope(db, game, nation, ch, """{"product":"timber","amount":10,"price":9}""");
        scope.Pending = new List<Order>
        {
            new() { Id = "o1", GameId = "g1", TurnId = "t1", NationId = "n1", CharacterId = "c1",
                Code = 310, Parameters = """{"product":"steel","amount":5,"price":9}""", Status = "pending" }
        };
        svc.CrossOrderConflicts(315, scope);
        Assert.Empty(scope.Errors);
    }

    [Fact]
    public void Validate_310_PriceRequired()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();

        var requires = svc.RequiresFor(310, Scope(db, game, nation, ch).Ctx);
        Assert.True(requires.First(f => f.Key == "price").Required);

        var scope = ValidateScope(db, game, nation, ch, """{"product":"steel","amount":10}""");
        svc.ValidateEstimateParams(310, scope, requires);
        Assert.NotEmpty(scope.Errors);
    }

    [Fact]
    public void RequiresFor_Market_HidesTakenProducts()
    {
        using var db = NewDb();
        var svc = new OrderEstimateService(db);
        var (game, nation, ch) = NewWorld();
        game.Turns.Add(new Turn
        {
            Id = "t1", GameId = "g1", Number = 1, Status = "orders_open",
            Deadline = DateTime.UtcNow.AddDays(7)
        });
        db.Games.Add(game);
        db.Orders.Add(new Order
        {
            Id = "o1", GameId = "g1", TurnId = "t1", NationId = "n1",
            CharacterId = "c1", Code = 310, Parameters = """{"product":"steel","amount":5,"price":9}""",
            Status = "pending"
        });
        db.SaveChanges();

        var opts = svc.RequiresFor(315, Scope(db, game, nation, ch).Ctx)
            .First(f => f.Key == "product").Options!;
        Assert.DoesNotContain(opts, o => o.Value == "steel");
        Assert.Contains(opts, o => o.Value == "timber");
    }
}
