namespace PanelForge.Domain.Entities.Story;

public sealed class StoryFact
{
    public Guid Id { get; private set; } = Guid.NewGuid();
    public Guid SeriesId { get; private set; }
    public Guid SubjectEntryId { get; private set; }
    public string Predicate { get; private set; } = "";
    public Guid? ObjectEntryId { get; private set; }
    public string? Value { get; private set; }
    public decimal FromChapter { get; private set; }
    public decimal? ToChapter { get; private set; }
    public string Source { get; private set; } = "";
    public Guid CreatedBy { get; private set; }
    public Guid UpdatedBy { get; private set; }
    public DateTime UpdatedAt { get; private set; }
    public uint RowVersion { get; private set; }

    private StoryFact() { }

    public StoryFact(Guid series, Guid subject, string predicate, Guid? target, string? value,
        decimal from, decimal? to, string source, Guid user)
    {
        if (series == Guid.Empty || source is not ("Manual" or "Migrated"))
            throw new ArgumentException("Series and source are required.");
        SeriesId = series;
        Source = source;
        CreatedBy = user;
        Update(subject, predicate, target, value, from, to, user);
    }

    public void Update(Guid subject, string predicate, Guid? target, string? value, decimal from, decimal? to, Guid user)
    {
        if (subject == Guid.Empty || target == Guid.Empty || user == Guid.Empty)
            throw new ArgumentException("Entry and author IDs must be valid.");
        if (predicate is not ("At" or "Status" or "Knows" or "Has" or "RelatesTo"))
            throw new ArgumentException("Unknown predicate.");
        if (predicate != "Status" && target == null)
            throw new ArgumentException("Object entry required.");
        if (predicate == "Status" && value is not ("Alive" or "Dead" or "Injured" or "Missing" or "Available"))
            throw new ArgumentException("Unknown status value.");
        if (value?.Length > 200 || !FitsChapter(from) || (to is decimal end && (!FitsChapter(end) || end <= from)))
            throw new ArgumentException("Invalid value length or chapter interval.");
        SubjectEntryId = subject;
        Predicate = predicate;
        ObjectEntryId = target;
        Value = value;
        FromChapter = from;
        ToChapter = to;
        UpdatedAt = DateTime.UtcNow;
        UpdatedBy = user;
    }

    public static StoryFact Restore(Guid id, Guid series, Guid subject, string predicate, Guid? target,
        string? value, decimal from, decimal? to, string source, Guid creator, Guid actor)
    {
        var fact = new StoryFact(series, subject, predicate, target, value, from, to, source, actor);
        fact.Id = id;
        fact.CreatedBy = creator;
        return fact;
    }

    private static bool FitsChapter(decimal n) => n is >= -9999.9m and <= 9999.9m && decimal.Round(n, 1) == n;
}
