using MEPBMmanager.Api.Services;
using MEPBMmanager.Domain.Entities;

namespace MEPBMmanager.Tests;

/// <summary>
/// Tormentas en mar abierto (MovementResolver.ApplyStorms): inmunidad por
/// habilidad nacional NO_STORMS y por artefactos 19/40/120 en mano del
/// comandante. Deterministas (inmunidad = 0 pérdidas con cualquier dado).
/// </summary>
public class MovementTests
{
    private static (Game Game, Navy Navy) NewSeaWorld(string nationName, string? artifactName)
    {
        var nation = new Nation
        {
            Id = "n1", GameId = "g1", Name = nationName, Allegiance = "neutral",
            Gold = 1000, Food = 500, Timber = 200, Leather = 100, Bronze = 100,
            Steel = 100, Mounts = 100, TaxRate = 30,
            Characters = new List<Character>(), Armies = new List<Army>(),
            PopulationCentres = new List<PopulationCentre>(), Navies = new List<Navy>(),
            Relations = new List<NationRelation>()
        };
        var cmd = new Character
        {
            Id = "c1", NationId = "n1", Name = "Admiral", Type = "commander",
            LocationHex = "10,10", CommandSkill = 20,
            Spells = new List<Spell>(), Artifacts = new List<Artifact>()
        };
        if (artifactName != null)
            cmd.Artifacts.Add(new Artifact
            {
                Id = "a1", NationId = "n1", Name = artifactName,
                HeldByCharacterId = "c1", LocationHex = null
            });
        nation.Characters.Add(cmd);
        var navy = new Navy
        {
            Id = "v1", NationId = "n1", LocationHex = "10,10", CommanderId = "c1",
            Warships = 5, Transports = 5
        };
        nation.Navies.Add(navy);
        var game = new Game { Id = "g1", Name = "Test", Status = "active" };
        game.Nations.Add(nation);
        return (game, navy);
    }

    private static List<HexTile> OpenWater() => new()
    {
        new HexTile { Id = "h1", GameId = "g1", Q = 10, R = 10, Terrain = "water" },
        new HexTile { Id = "h2", GameId = "g1", Q = 11, R = 10, Terrain = "water" },
        new HexTile { Id = "h3", GameId = "g1", Q = 12, R = 10, Terrain = "water" },
    };

    [Fact]
    public void MoveNavy_NoStormsNation_KeepsShips()
    {
        var (game, navy) = NewSeaWorld("Blind Sorcerer", null);

        new MovementResolver(new Random(7)).MoveNavy(navy, "12,10", game, OpenWater());

        Assert.Equal(5, navy.Warships);
        Assert.Equal(5, navy.Transports);
    }

    [Theory]
    [InlineData("Staff of Storms")]
    [InlineData("Gaergil")]
    [InlineData("Amulet of Sea Mastery")]
    public void MoveNavy_StormWardArtifact_KeepsShips(string artifactName)
    {
        var (game, navy) = NewSeaWorld("Test Nation", artifactName);

        new MovementResolver(new Random(7)).MoveNavy(navy, "12,10", game, OpenWater());

        Assert.Equal(5, navy.Warships);
        Assert.Equal(5, navy.Transports);
    }

    [Fact]
    public void MoveNavy_UnprotectedNavy_MessageMentionsStorms_WhenHit()
    {
        // Sin inmunidad el resultado depende del dado: solo se verifica que el
        // mensaje cuadra con las pérdidas (0 o más, nunca negativas).
        var (game, navy) = NewSeaWorld("Test Nation", null);

        var result = new MovementResolver(new Random(7)).MoveNavy(navy, "12,10", game, OpenWater());
        var lost = 10 - navy.Warships - navy.Transports;

        Assert.True(lost >= 0);
        Assert.Equal(lost > 0, result.Message.Contains("storms:"));
    }
}
