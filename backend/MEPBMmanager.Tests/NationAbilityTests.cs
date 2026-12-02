using MEPBMmanager.Domain.Constants;

namespace MEPBMmanager.Tests;

public class NationAbilityTests
{
    [Fact]
    public void RecruitTraining_DefaultIs10()
    {
        Assert.Equal(10, NationAbilities.RecruitTrainingFor(null, "HeavyInfantry"));
        Assert.Equal(10, NationAbilities.RecruitTrainingFor("No Such Nation", "Archers"));
    }

    [Fact]
    public void HasForNation_UnknownAbilityIsFalse()
    {
        Assert.False(NationAbilities.HasForNation("Dwarves", "NO_SUCH_ABILITY"));
        Assert.False(NationAbilities.HasForNation(null, "HIRE_FREE"));
    }

    [Fact]
    public void HasForNation_KnownAbilities()
    {
        Assert.True(NationAbilities.HasForNation("White Wizard", "HIRE_FREE"));
        Assert.True(NationAbilities.HasForNation("white-wizard", "HIRE_FREE"));
    }

    [Fact]
    public void CanLearnLostSpell_Restricted()
    {
        // 508 Conjure Mounts learnable only by listed nations
        Assert.False(NationAbilities.CanLearnLostSpell("Dwarves", 508));
    }

    [Fact]
    public void HireArmyCost_Positive()
    {
        Assert.True(NationAbilities.HireArmyCost(null) > 0);
        Assert.True(NationAbilities.HireArmyCost("Dwarves") > 0);
    }

    [Fact]
    public void ForceMarchLossDice_Tiers()
    {
        // NONE: 0 siempre
        Assert.Equal((0, 0), NationAbilities.ForceMarchLossDice("riders-of-rohan", fed: true));
        Assert.Equal((0, 0), NationAbilities.ForceMarchLossDice("riders-of-rohan", fed: false));
        // FED_12: 1-2 con comida, 2-5 sin ella
        Assert.Equal((1, 2), NationAbilities.ForceMarchLossDice("dunadan-rangers", fed: true));
        Assert.Equal((2, 5), NationAbilities.ForceMarchLossDice("dunadan-rangers", fed: false));
        // HARDY: igual forzando (el +1-2 quieto está pendiente)
        Assert.Equal((1, 2), NationAbilities.ForceMarchLossDice("woodmen", fed: true));
        Assert.Equal((2, 5), NationAbilities.ForceMarchLossDice("woodmen", fed: false));
        // Sin habilidad (northmen): base orden 860, 1-5 en ambos casos
        Assert.Equal((1, 5), NationAbilities.ForceMarchLossDice("northmen", fed: true));
        Assert.Equal((1, 5), NationAbilities.ForceMarchLossDice("northmen", fed: false));
        Assert.Equal((1, 5), NationAbilities.ForceMarchLossDice(null, fed: true));
    }

    [Fact]
    public void DisplayNames_BothLanguages()
    {
        Assert.True(NationAbilities.DisplayNames.Count > 20);
        Assert.True(NationAbilities.DisplayNamesEn.Count >= NationAbilities.DisplayNames.Count);
    }
}
