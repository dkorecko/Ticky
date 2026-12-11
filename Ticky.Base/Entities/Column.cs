namespace Ticky.Base.Entities;

public class Column : AbstractDbEntity, IOrderable, IDeletable
{
    public required string Name { get; set; }
    public required int BoardId { get; set; }
    public required int Index { get; set; }

    [Display(Name = "Max Cards (0 = unlimited)")]
    public int MaxCards { get; set; }

    [Display(Name = "Count cards within this column as finished")]
    public bool Finished { get; set; }

    /// <summary>Cards here aren't ready to be worked on yet, like ideas, so Your work leaves them out.</summary>
    [Display(Name = "Cards within this column aren't ready to be worked on yet (hidden from Your work)")]
    public bool NotReady { get; set; }
    public bool Collapsed { get; set; }

    public virtual Board Board { get; set; } = null!;
    public virtual List<Card> Cards { get; set; } = [];

    [Display(Name = "New card placement")]
    public CardPlacement NewCardPlacement { get; set; } = CardPlacement.Bottom;

    /// <summary>
    /// Whether the column holds its maximum number of cards, so no more can be added. Archived cards don't count, as
    /// the board doesn't show them. Needs <see cref="Cards"/> loaded.
    /// </summary>
    public bool IsFull() => MaxCards != 0 && Cards.Count(x => x.ArchivedAt is null) >= MaxCards;
}
