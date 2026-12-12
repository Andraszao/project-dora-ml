using System.Text.Json.Nodes;
using Doryn.Automation.Actions;
using Doryn.Automation.Json;
using Xunit;

namespace Doryn.Tests;

/// <summary>The registered primitives and the guards every one of them passes through.</summary>
[Trait(Bricks.Trait, Bricks.Automation)]
public class ActionTests
{
    private static readonly ActionRegistry Registry = ActionRegistry.Default();

    private static Permissions Grant(ActionScope scopes, string[]? hosts = null, string[]? roots = null) => new(scopes, hosts ?? [], roots ?? []);

    private static JsonNode? Call(string action, string paramsJson, ActionContext? context = null) =>
        Registry.Find(action)!.Execute((JsonObject)JsonNode.Parse(paramsJson)!, context ?? new ActionContext(ActionEnvironment.DryRun(), Permissions.PureOnly));

    [Fact]
    public void RegistryHoldsOnlyTheSixFamiliesAndDeclaresScopes()
    {
        var names = Registry.All.Select(a => a.Name).ToList();
        Assert.All(names, n => Assert.Matches("^(http|file|json|math|text|schedule)\\.[a-z_]+$", n));
        Assert.Equal(names.Order(StringComparer.Ordinal), names);
        Assert.Equal(ActionScope.HttpRead, Registry.Find("http.get")!.Scope);
        Assert.Equal(ActionScope.HttpWrite, Registry.Find("http.post")!.Scope);
        Assert.Equal(ActionScope.FileWrite, Registry.Find("file.write")!.Scope);
        Assert.All(Registry.All.Where(a => a.Name.Split('.')[0] is "json" or "math" or "text" or "schedule"),
                   a => Assert.Equal(ActionScope.None, a.Scope));
        Assert.Throws<ArgumentException>(() => new ActionRegistry([new TextUpper(), new TextUpper()]));
    }

    [Fact]
    public void PureActionsComputeTheDocumentedResults()
    {
        Assert.Equal("HELLO", Call("text.upper", """{"text":"hello"}""")!.GetValue<string>());
        Assert.Equal("a-b-c", Call("text.replace", """{"text":"a b c","find":" ","with":"-"}""")!.GetValue<string>());
        Assert.Equal("""["a","b",""]""", JsonValues.ToCompact(Call("text.split", """{"text":"a,b,","separator":","}""")));
        Assert.Equal("x1true", Call("text.concat", """{"parts":["x",1,true]}""")!.GetValue<string>());
        Assert.Equal("""{"count":3}""", JsonValues.ToCompact(Call("text.word_count", """{"text":"  one two\tthree\n"}""")));
        Assert.Equal("""{"length":5}""", JsonValues.ToCompact(Call("text.length", """{"text":"hello"}""")));
        Assert.Equal("""{"value":0.3}""", JsonValues.ToCompact(Call("math.eval", """{"expr":"a + b","variables":{"a":0.1,"b":0.2}}""")));
        Assert.Equal("""{"value":6.6}""", JsonValues.ToCompact(Call("math.sum", """{"values":[1.1,2.2,3.3]}""")));
        Assert.Equal("""{"a":1,"b":3}""", JsonValues.ToCompact(Call("json.merge", """{"a":{"a":1,"b":2},"b":{"b":3}}""")));
        Assert.Equal("2", JsonValues.ToCompact(Call("json.get", """{"value":{"x":[1,{"y":2}]},"path":"x[1].y"}""")));
        Assert.Equal("""{"k":[1]}""", Call("json.stringify", """{"value":{"k":[1]}}""")!.GetValue<string>());
        Assert.Equal("""{"next":"2026-01-01T01:00Z"}""", JsonValues.ToCompact(Call("schedule.next", """{"cron":"0 * * * *"}""")));
        Assert.Equal("""{"next":"2026-06-01T00:00Z"}""", JsonValues.ToCompact(Call("schedule.next", """{"cron":"0 0 1 * *","after":"2026-05-20T00:00Z"}""")));
    }

    [Theory]
    [InlineData("json.parse", """{"text":"{nope"}""", "not JSON")]
    [InlineData("json.parse", """{"text":"{\"a\":1,\"a\":2}"}""", "not JSON: duplicate key \"a\"")]
    [InlineData("json.get", """{"value":{"x":1},"path":"y"}""", "no field 'y'")]
    [InlineData("json.get", """{"value":[1],"path":"[3]"}""", "past the end")]
    [InlineData("math.eval", """{"expr":"1/0"}""", "division by zero")]
    [InlineData("math.sum", """{"values":[1,"2"]}""", "must be a number")]
    [InlineData("text.replace", """{"text":"a","find":"","with":"b"}""", "can't be empty")]
    [InlineData("schedule.next", """{"cron":"* * *"}""", "5 fields")]
    public void PureActionsReportExpectedFailures(string action, string parameters, string expected)
    {
        var e = Assert.Throws<ActionException>(() => Call(action, parameters));
        Assert.Contains(expected, e.Message);
    }

    [Fact]
    public void ScopedActionsNeedTheirScopeAtRunTime()
    {
        var files = new Dictionary<string, string> { ["notes/a.txt"] = "hi" };
        var none = new ActionContext(ActionEnvironment.DryRun(files), Grant(ActionScope.None, roots: ["notes"]));
        Assert.Contains("file.read was not granted", Assert.Throws<ActionException>(() => Call("file.read", """{"path":"notes/a.txt"}""", none)).Message);
        var read = new ActionContext(ActionEnvironment.DryRun(files), Grant(ActionScope.FileRead, roots: ["notes"]));
        Assert.Equal("hi", Call("file.read", """{"path":"notes/a.txt"}""", read)!["content"]!.GetValue<string>());
        Assert.Contains("file.write was not granted", Assert.Throws<ActionException>(() => Call("file.write", """{"path":"notes/b.txt","content":"x"}""", read)).Message);
        var get = new ActionContext(ActionEnvironment.DryRun(), Grant(ActionScope.HttpRead, hosts: ["api.example.com"]));
        Assert.Contains("http.write was not granted",
                        Assert.Throws<ActionException>(() => Call("http.post", """{"url":"https://api.example.com/x","body":{}}""", get)).Message);
    }

    [Theory]
    [InlineData("notes/../secrets.txt", "'..'")]
    [InlineData("/etc/passwd", "relative path")]
    [InlineData("notes\\a.txt", "relative path")]
    [InlineData("C:/x.txt", "relative path")]
    [InlineData("notesx/a.txt", "outside the declared file roots")]
    [InlineData("other/a.txt", "outside the declared file roots")]
    [InlineData("notes//a.txt", "empty segments")]
    [InlineData("./notes/a.txt", "'.'")]
    public void PathsStayUnderTheDeclaredRoots(string path, string expected)
    {
        var context = new ActionContext(ActionEnvironment.DryRun(), Grant(ActionScope.FileRead | ActionScope.FileWrite, roots: ["notes/"]));
        Assert.Contains(expected, Assert.Throws<ActionException>(() => context.ReadFile(path)).Message);
        Assert.Contains(expected, Assert.Throws<ActionException>(() => context.WriteFile(path, "x")).Message);
    }

    [Theory]
    [InlineData("https://evil.example.com/x", "not in the declared http_hosts")]
    [InlineData("https://api.example.com.evil.net/x", "not in the declared http_hosts")]
    [InlineData("https://user:pw@api.example.com/x", "credentials")]
    [InlineData("ftp://api.example.com/x", "http(s) URL")]
    [InlineData("file:///etc/passwd", "http(s) URL")]
    [InlineData("/relative", "http(s) URL")]
    public void UrlsStayOnTheDeclaredHosts(string url, string expected)
    {
        var context = new ActionContext(ActionEnvironment.DryRun(), Grant(ActionScope.HttpRead, hosts: ["api.example.com"]));
        Assert.Contains(expected, Assert.Throws<ActionException>(() => context.Fetch("GET", url, null)).Message);
    }

    [Fact]
    public void DryRunHttpAnswersOnlyFromFixtures()
    {
        var env = ActionEnvironment.DryRun(http: [("GET", "https://api.example.com/x", 200, "ok")]);
        var context = new ActionContext(env, Grant(ActionScope.HttpRead, hosts: ["api.example.com"]));
        Assert.Equal("""{"status":200,"body":"ok"}""", JsonValues.ToCompact(Call("http.get", """{"url":"https://api.example.com/x"}""", context)));
        Assert.Contains("no fixture", Assert.Throws<ActionException>(() => Call("http.get", """{"url":"https://api.example.com/y"}""", context)).Message);
    }

    [Fact]
    public void SandboxFileStoreKeepsFilesInsideItsRoot()
    {
        string root = Path.Combine(Path.GetTempPath(), "doryn-sandbox-" + Guid.NewGuid().ToString("N"));
        string outside = root + "-outside.txt";
        try
        {
            var store = new SandboxFileStore(root);
            store.WriteText("notes/a.txt", "one");
            Assert.Equal("one", store.ReadText("notes/a.txt"));
            Assert.Equal(["a.txt"], store.List("notes"));
            Assert.False(File.Exists(Path.Combine(root, "notes", "a.txt.doryn-tmp")));
            Assert.Throws<ActionException>(() => store.ReadText("../" + Path.GetFileName(outside)));
            File.WriteAllText(outside, "secret");
            File.CreateSymbolicLink(Path.Combine(root, "notes", "link.txt"), outside);
            Assert.Contains("link", Assert.Throws<ActionException>(() => store.ReadText("notes/link.txt")).Message);
            Assert.Contains("no file", Assert.Throws<ActionException>(() => store.ReadText("notes/none.txt")).Message);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
            File.Delete(outside);
        }
    }

    [Fact]
    public void FixtureFileStoreListsOneLevelAndKeepsWritesInMemory()
    {
        var store = new FixtureFileStore(new Dictionary<string, string> { ["n/a.txt"] = "1", ["n/sub/b.txt"] = "2", ["m/c.txt"] = "3" });
        Assert.Equal(["a.txt", "sub"], store.List("n"));
        store.WriteText("n/new.txt", "4");
        Assert.Equal("4", store.ReadText("n/new.txt"));
        Assert.Throws<ActionException>(() => store.List("zzz"));
    }
}
