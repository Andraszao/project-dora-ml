using System.Text;

namespace Doryn.Model;

/// <summary>Special token ids (SPEC.md §2). Ids 0–255 are raw bytes.</summary>
public static class SpecialTokens
{
    public const int Pad = 256;
    public const int Bos = 257;
    public const int Eos = 258;
    public const int Bot = 259;       // begin of thought: the loop runs here adaptively
    public const int Eot = 260;       // end of thought: forced after the loop halts
    public const int User = 261;
    public const int Assistant = 262;
    public const int Plan = 263;      // the JSON ActionPlan follows

    public static readonly string[] Names = ["<|pad|>", "<|bos|>", "<|eos|>", "<|bot|>", "<|eot|>", "<|user|>", "<|assistant|>", "<|plan|>"];

    public static bool IsSpecial(int id) => id >= 256;
}

/// <summary>Byte-level tokenizer, kind 1: UTF-8 bytes plus eight specials. No merges, so no vocabulary file.</summary>
public static class ByteTokenizer
{
    public const int Kind = 1;
    public const int VocabSize = 264;

    public static List<int> Encode(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var ids = new List<int>(bytes.Length);
        foreach (byte b in bytes) ids.Add(b);
        return ids;
    }

    /// <summary>The prompt template: &lt;|bos|&gt;&lt;|user|&gt; text &lt;|assistant|&gt;&lt;|bot|&gt;. The loop thinks at the final &lt;|bot|&gt;.</summary>
    public static List<int> PromptTemplate(string prompt)
    {
        var ids = new List<int> { SpecialTokens.Bos, SpecialTokens.User };
        ids.AddRange(Encode(prompt));
        ids.Add(SpecialTokens.Assistant);
        ids.Add(SpecialTokens.Bot);
        return ids;
    }

    /// <summary>Text of the byte tokens; specials are dropped. Invalid UTF-8 decodes to U+FFFD.</summary>
    public static string Decode(IEnumerable<int> ids)
    {
        var bytes = ids.Where(id => id is >= 0 and < 256).Select(id => (byte)id).ToArray();
        return Encoding.UTF8.GetString(bytes);
    }

    /// <summary>A readable name for one id (for traces): printable ASCII as itself, other bytes as \xNN, specials by name.</summary>
    public static string Display(int id) => id switch
    {
        >= 256 and < VocabSize => SpecialTokens.Names[id - 256],
        >= 0x20 and < 0x7F => ((char)id).ToString(),
        >= 0 and < 256 => $"\\x{id:X2}",
        _ => $"<{id}?>",
    };
}
