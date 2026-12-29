namespace MesetaOverlayProbe;

internal sealed record WindowTarget(nint Handle, uint ProcessId, uint ThreadId, string Title,
    long ProcessStart = 0, string? ExecutableName = null)
{
    internal bool SameIdentity(WindowTarget other) => Handle == other.Handle && ProcessId == other.ProcessId
        && ThreadId == other.ThreadId && ProcessStart == other.ProcessStart;

    public override string ToString() => ExecutableName is null
        ? $"{Title}  (PID {ProcessId})" : $"{Title}  ({ExecutableName}, PID {ProcessId})";
}

internal readonly record struct NgsWindowCandidate(WindowTarget Target, int Width, int Height, bool Minimized);

internal enum NgsSearchStatus { Waiting, Ambiguous, Confirming, Found }

internal sealed class NgsWindowSelection
{
    internal const string ExecutableName = "pso2.exe";
    private const int MinimumWidth = 480;
    private const int MinimumHeight = 270;
    private WindowTarget? pending;

    internal void Reset() => pending = null;

    internal (NgsSearchStatus Status, WindowTarget? Target) Observe(IEnumerable<NgsWindowCandidate> input)
    {
        var candidates = input.Where(IsEligible).ToArray();
        if (candidates.Length == 0)
        {
            Reset();
            return (NgsSearchStatus.Waiting, null);
        }

        NgsWindowCandidate chosen;
        if (candidates.Length == 1)
            chosen = candidates[0];
        else
        {
            var withGameTitle = candidates.Where(candidate => HasGameTitle(candidate.Target.Title)).ToArray();
            if (withGameTitle.Length != 1)
            {
                Reset();
                return (NgsSearchStatus.Ambiguous, null);
            }
            chosen = withGameTitle[0];
        }

        bool stable = pending?.SameIdentity(chosen.Target) == true;
        if (stable)
        {
            Reset();
            return (NgsSearchStatus.Found, chosen.Target);
        }
        pending = chosen.Target;
        return (NgsSearchStatus.Confirming, null);
    }

    private static bool IsEligible(NgsWindowCandidate candidate)
    {
        WindowTarget window = candidate.Target;
        if (!IsGameExecutable(window.ExecutableName) || window.ProcessStart <= 0
            || string.IsNullOrWhiteSpace(window.Title) || IsAuxiliaryTitle(window.Title))
            return false;

        return (candidate.Width >= MinimumWidth && candidate.Height >= MinimumHeight)
            || (candidate.Minimized && HasGameTitle(window.Title));
    }

    internal static bool IsGameExecutable(string? name) =>
        string.Equals(name, ExecutableName, StringComparison.OrdinalIgnoreCase);

    private static bool IsAuxiliaryTitle(string title) =>
        title.Contains("launcher", StringComparison.OrdinalIgnoreCase)
        || title.Contains("ランチャー", StringComparison.Ordinal)
        || title.Contains("gameguard", StringComparison.OrdinalIgnoreCase)
        || title.Contains("anti-cheat", StringComparison.OrdinalIgnoreCase);

    private static bool HasGameTitle(string title) =>
        title.Contains("PHANTASY STAR ONLINE 2", StringComparison.OrdinalIgnoreCase)
        || title.Contains("PSO2", StringComparison.OrdinalIgnoreCase)
        || title.Contains("ファンタシースターオンライン2", StringComparison.Ordinal)
        || title.Contains("ファンタシースターオンライン２", StringComparison.Ordinal);
}
