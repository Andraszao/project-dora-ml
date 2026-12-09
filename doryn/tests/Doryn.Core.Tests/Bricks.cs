using System.Reflection;
using Xunit;

namespace Doryn.Tests;

/// <summary>The brick traits. bricks.sh runs each gate with <c>--filter Brick=…</c>.</summary>
public static class Bricks
{
    public const string Trait = "Brick";
    public const string Scaffold = "0-scaffold";
    public const string Tensor = "1-tensor";
    public const string Model = "2-model";
    public const string Weights = "3-weights";
    public const string Automation = "4-automation";
    public const string Cli = "5-cli";

    public static readonly string[] All = [Scaffold, Tensor, Model, Weights, Automation, Cli];
}

[Trait(Bricks.Trait, Bricks.Scaffold)]
public class ScaffoldTests
{
    /// <summary>A test outside every gate would never run in bricks.sh; a test in two gates would blur which brick broke.</summary>
    [Fact]
    public void EveryTestClassHasExactlyOneBrickTrait()
    {
        var testClasses = typeof(ScaffoldTests).Assembly.GetTypes()
            .Where(t => t.GetMethods().Any(m => m.GetCustomAttributes<FactAttribute>(inherit: true).Any()))
            .ToList();
        Assert.NotEmpty(testClasses);
        foreach (var type in testClasses)
        {
            var bricks = type.CustomAttributes
                .Where(a => a.AttributeType == typeof(TraitAttribute) && (string?)a.ConstructorArguments[0].Value == Bricks.Trait)
                .Select(a => (string?)a.ConstructorArguments[1].Value)
                .ToList();
            Assert.True(bricks.Count == 1, $"{type.Name} has {bricks.Count} brick traits");
            Assert.Contains(bricks[0], Bricks.All);
        }
    }

    [Fact]
    public void CoreHasNoPackageOrNativeDependencies()
    {
        var core = typeof(Doryn.Tensors.Kernels).Assembly;
        var allowed = new[] { "System", "Microsoft.Win32", "netstandard", "mscorlib" };
        foreach (var reference in core.GetReferencedAssemblies())
            Assert.True(allowed.Any(p => reference.Name!.StartsWith(p, StringComparison.Ordinal)),
                        $"Doryn.Core references {reference.Name}, which isn't part of the .NET runtime");
    }
}
