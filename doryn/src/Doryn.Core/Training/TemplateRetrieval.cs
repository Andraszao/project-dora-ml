using Doryn.Automation.Planning;

namespace Doryn.Training;

/// <summary>What B0 answered for one request: the training example it retrieved, the runs it read and its output.</summary>
public sealed record RetrievalAnswer(string RetrievedId, double Similarity, IReadOnlyList<string> Runs, int SlotsFilled, string Output);

/// <summary>
/// B0, template retrieval (PATHWAY §6). No training: for a request, take the training request with the highest Jaccard
/// similarity of token sets (§3.5's tokens; a tie goes to the lowest id, ordinal), copy its gold output, and fill its
/// value slots, in order, with the request's runs of tokens that the retrieved template doesn't contain.
/// </summary>
/// <remarks>
/// <para>The template is the retrieved request with its value spans removed. A run is the text between two template
/// tokens (or an end of the request) that holds at least one other token, trimmed of whitespace and <c>,.;:!?</c> at
/// both ends. The i-th run fills the i-th slot by position in the retrieved request; a slot without a run, or whose run
/// doesn't parse as that slot's kind (<see cref="DataGenerator.ParseSlot"/>), keeps its training value. The output is
/// the retrieved family's plan rebuilt from the retrieved cue choices and the filled values; a U or O example's reply
/// is copied as it is.</para>
/// <para>B0 reads the retrieved training example's annotations (its value spans and cue choices), never the scored
/// example's. A query: it changes nothing.</para>
/// </remarks>
public sealed class TemplateRetrieval
{
    private static readonly char[] TrimChars = [' ', '\t', ',', '.', ';', ':', '!', '?'];

    private readonly DataGenerator _generator;
    private readonly IReadOnlyList<Example> _train;
    private readonly HashSet<string>[] _tokens;
    private readonly HashSet<string>[] _template;

    public TemplateRetrieval(DataGenerator generator, IReadOnlyList<Example> train)
    {
        if (train.Count == 0) throw new DataException("B0 needs training examples");
        _generator = generator;
        _train = [.. train.OrderBy(e => e.Id, StringComparer.Ordinal)];
        _tokens = new HashSet<string>[_train.Count];
        _template = new HashSet<string>[_train.Count];
        for (int i = 0; i < _train.Count; i++)
        {
            var e = _train[i];
            _tokens[i] = new HashSet<string>(OverlapAudit.Tokens(e.Request), StringComparer.Ordinal);
            var skeleton = e.Request.ToCharArray();
            foreach (var v in e.Values)
                for (int c = v.Start; c < v.Start + v.Length; c++) skeleton[c] = ' ';
            _template[i] = new HashSet<string>(OverlapAudit.Tokens(new string(skeleton)), StringComparer.Ordinal);
        }
    }

    public static double Jaccard(IReadOnlySet<string> a, IReadOnlySet<string> b)
    {
        if (a.Count == 0 && b.Count == 0) return 1;
        int shared = a.Count(b.Contains);
        return (double)shared / (a.Count + b.Count - shared);
    }

    /// <summary>The training example B0 retrieves: highest similarity, then lowest id.</summary>
    public (int Index, double Similarity) Retrieve(string request)
    {
        var tokens = new HashSet<string>(OverlapAudit.Tokens(request), StringComparer.Ordinal);
        return Best(tokens, _tokens);
    }

    /// <summary>The candidate most similar to <paramref name="tokens"/>, the first (lowest id) among equals.</summary>
    internal static (int Index, double Similarity) Best(IReadOnlySet<string> tokens, IReadOnlyList<HashSet<string>> candidates)
    {
        int best = 0;
        double bestScore = -1;
        for (int i = 0; i < candidates.Count; i++)
        {
            double s = Jaccard(tokens, candidates[i]);
            if (s > bestScore) { bestScore = s; best = i; }
        }
        return (best, bestScore);
    }

    /// <summary>The request's runs of tokens the template doesn't contain, in order.</summary>
    public static IReadOnlyList<string> Runs(string request, IReadOnlySet<string> template)
    {
        var spans = OverlapAudit.TokenSpans(request);
        var runs = new List<string>();
        int gapStart = 0;
        bool holdsOther = false;
        foreach (var t in spans)
        {
            if (template.Contains(t.Token))
            {
                if (holdsOther) runs.Add(request[gapStart..t.Start].Trim(TrimChars));
                gapStart = t.End;
                holdsOther = false;
            }
            else holdsOther = true;
        }
        if (holdsOther) runs.Add(request[gapStart..].Trim(TrimChars));
        return runs;
    }

    public RetrievalAnswer Answer(string request)
    {
        var (index, similarity) = Retrieve(request);
        var retrieved = _train[index];
        var runs = Runs(request, _template[index]);
        var slots = retrieved.Values.OrderBy(v => v.Start).ToList();
        var texts = slots.ToDictionary(v => v.Slot, v => v.Text, StringComparer.Ordinal);
        int filled = 0;
        for (int i = 0; i < slots.Count && i < runs.Count; i++)
        {
            if (DataGenerator.ParseSlot(slots[i].Slot, runs[i], _generator.Separators) is null) continue;
            texts[slots[i].Slot] = runs[i];
            filled++;
        }
        string output = _generator.Rebuild(retrieved.Family, retrieved.Cues, texts) ?? retrieved.Output;
        return new RetrievalAnswer(retrieved.Id, similarity, runs, filled, output);
    }
}

/// <summary>
/// The register-form B0 (PATHWAY §12, 2026-12-14; reported beside B0, never a bar): retrieval as <see cref="TemplateRetrieval"/>
/// does it, but on request view 1's text, and the retrieved training example's gold in that view, so a P plan copies
/// its registers by number (<see cref="DataGenerator.InView"/>). Score the answer in the view it gives.
/// </summary>
public sealed class RegisterRetrieval
{
    public const int View = 1;

    private readonly IReadOnlyList<Example> _train;
    private readonly HashSet<string>[] _tokens;

    public RegisterRetrieval(DataGenerator generator, IReadOnlyList<Example> train)
    {
        if (train.Count == 0) throw new DataException("B0 needs training examples");
        _train = [.. train.OrderBy(e => e.Id, StringComparer.Ordinal).Select(e => generator.InView(e, View))];
        _tokens = [.. _train.Select(e => new HashSet<string>(OverlapAudit.Tokens(e.Request), StringComparer.Ordinal))];
    }

    /// <summary>The retrieved example's id and its gold in view 1, with the request's view 1 to score it in.</summary>
    public (string RetrievedId, string Output, RequestView View) Answer(string request)
    {
        var view = RequestView.Of(request, View);
        var tokens = new HashSet<string>(OverlapAudit.Tokens(view.Text), StringComparer.Ordinal);
        int best = TemplateRetrieval.Best(tokens, _tokens).Index;
        return (_train[best].Id, _train[best].Output, view);
    }
}
