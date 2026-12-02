using MEPBMmanager.Api.Orders;
using MEPBMmanager.Domain.Constants;

namespace MEPBMmanager.Tests;

/// <summary>
/// NATION_ES cubre las 31 naciones sin huecos (28/31 en su día): cada nombre
/// canónico de Nations.AllNations tiene traducción ES (los nombres propios
/// se quedan igual). Candado contra regresiones.
/// </summary>
public class NationEsTests
{
    private static readonly Dictionary<string, string> ExpectedEs = new()
    {
        ["The Woodmen"] = "Hombres del Bosque",
        ["Northmen"] = "Hombres del Norte",
        ["Arthedain"] = "Arthedain",
        ["Cardolan"] = "Cardolan",
        ["Northern Gondor"] = "Gondor del Norte",
        ["Southern Gondor"] = "Gondor del Sur",
        ["Dwarves"] = "Enanos",
        ["Sinda Elves"] = "Elfos Sindar",
        ["Noldo Elves"] = "Elfos Noldor",
        ["Éothraim"] = "Éothraim",
        ["Witch-king"] = "Rey Brujo",
        ["Dragon Lord"] = "Señor de los Dragones",
        ["Dog Lord"] = "Señor de los Perros",
        ["Cloud Lord"] = "Señor de las Nubes",
        ["Blind Sorcerer"] = "Hechicero Ciego",
        ["Ice King"] = "Rey de Hielo",
        ["Quiet Avenger"] = "Vengador Silencioso",
        ["Fire King"] = "Rey del Fuego",
        ["Long Rider"] = "Jinete Largo",
        ["Dark Lieutenants"] = "Lugartenientes Oscuros",
        ["Corsairs"] = "Corsarios",
        ["Haradwaith"] = "Haradwaith",
        ["Dunlendings"] = "Dunlendinos",
        ["Rhudaur"] = "Rhudaur",
        ["Easterlings"] = "Orientales",
        ["Dúnadan Rangers"] = "Montaraces Dúnedain",
        ["Riders of Rohan"] = "Jinetes de Rohan",
        ["Silvan Elves"] = "Elfos Silvanos",
        ["White Wizard"] = "Mago Blanco",
        ["Khand Easterlings"] = "Orientales de Khand",
        ["Rhûn Easterlings"] = "Orientales de Rhûn",
    };

    [Fact]
    public void NationDisplayName_CoversAll31Nations()
    {
        Assert.Equal(31, Nations.AllNations.Length);
        Assert.Equal(31, ExpectedEs.Count);
        foreach (var nation in Nations.AllNations)
        {
            Assert.True(ExpectedEs.TryGetValue(nation.Name, out var expected),
                $"sin ES esperado para {nation.Name}");
            Assert.Equal(expected, OrderTexts.NationDisplayName("es", nation.Name));
        }
    }

    [Fact]
    public void NationDisplayName_AliasesAndPassthrough()
    {
        Assert.Equal("Hombres del Bosque", OrderTexts.NationDisplayName("es", "Woodmen"));
        Assert.Equal("Rey Brujo", OrderTexts.NationDisplayName("es", "Witch King"));
        Assert.Equal("Éothraim", OrderTexts.NationDisplayName("es", "Eothraim"));
        Assert.Equal("Montaraces Dúnedain", OrderTexts.NationDisplayName("es", "Dunadan Rangers"));
        Assert.Equal("Orientales de Rhûn", OrderTexts.NationDisplayName("es", "Rhun Easterlings"));
        Assert.Equal("Woodmen", OrderTexts.NationDisplayName("en", "Woodmen"));
        Assert.Equal("No Such Nation", OrderTexts.NationDisplayName("es", "No Such Nation"));
    }
}
