namespace MEPBMmanager.Domain.Entities;

public class MarketPrice
{
    public string Id { get; set; } = string.Empty;
    public string GameId { get; set; } = string.Empty;
    public string Good { get; set; } = string.Empty;
    public int BuyPrice { get; set; } = 100;
    public int SellPrice { get; set; } = 50;
    public int Supply { get; set; } = 1000;

    /// <summary>Original price at game start (PUO). Fixed.</summary>
    public int OriginalUnitPrice { get; set; }

    /// <summary>Original supply at game start (POO). Fixed. 10% of total production.</summary>
    public int OriginalSupply { get; set; }

    public Game Game { get; set; } = null!;
}
