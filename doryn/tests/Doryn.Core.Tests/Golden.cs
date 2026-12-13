namespace Doryn.Tests;

/// <summary>
/// Pinned output hashes. Each is the FNV-1a 64 of a fixed computation's output bits. They hold on every machine and with
/// hardware intrinsics disabled; a change here must come with a deliberate, documented change to the arithmetic.
/// </summary>
public static class Golden
{
    public const string KernelProbe = "8f54f50c0c556ffb";
    public const string TinyChat = "9322fd08fd0c2058";
    public const string TinyPlan = "3619035376181950";
    public const string TinySampled = "720cdeaa67262aaf";
    public const string TinyDwt = "3b3757bb84b6a238";
    public const string Adam = "687bda448c50d5ef";

    // B-19: five steps of each arm on the tiny preset (TrainerTests), the final and the averaged parameters. The other
    // pins don't span a training run, so without these arm64 checked the trainer only against itself.
    public const string TrainA0 = "c598604407d1c435";
    public const string TrainA1 = "a45a412b094988f9";
    public const string TrainA2 = "cea4b73290669f2d";
    // Pass 2 (PATHWAY_NEXT §7, item 4): A2-O's five steps, which reset Adam at steps 2, 3 and 4.
    public const string TrainA2O = "739c7d0672e09749";
    // Pass 2 (PATHWAY §12, 2026-12-13): A2-1's five steps, A2's stages at one core iteration each.
    public const string TrainA2One = "511723e3af40b065";
}
