using System;
using System.Collections.Generic;
using Ambysto.Optimer.Core.Cleanup;
using Ambysto.Optimer.Core.Monitor;

namespace Ambysto.Optimer.Core.Licensing;

/// <summary>Decides which background alerts a sample raises (docs/spec/03-free-pro.md, Pro). The real one is in the private module.</summary>
public interface IAlertEvaluator
{
    /// <summary>The alerts raised by <paramref name="snapshot"/> at <paramref name="nowUtc"/>; none when <paramref name="alertsEnabled"/> is false.</summary>
    IReadOnlyList<TriggeredAlert> Evaluate(MonitorSnapshot snapshot, DateTimeOffset nowUtc, bool alertsEnabled);
}

/// <summary>The two Pro features, behind one seam. The public build has <see cref="NoProFeatures"/>; a release build adds the
/// private module, which implements this. The licence check, the key box and the controls a key unlocks stay in the public code and
/// decide only whether the locked state shows.</summary>
public interface IProFeatures
{
    /// <summary>False when this build holds no Pro features.</summary>
    bool Available { get; }

    /// <summary>A background-alert evaluator; null when unavailable.</summary>
    IAlertEvaluator? CreateAlertEvaluator();

    /// <summary>The cleanup report as JSON or Markdown text; null when unavailable.</summary>
    string? FormatReport(CleanupRunReport report, bool asJson);
}

/// <summary>The public build: no Pro feature is available, whatever the key says.</summary>
public sealed class NoProFeatures : IProFeatures
{
    /// <summary>The one instance.</summary>
    public static NoProFeatures Instance { get; } = new();

    private NoProFeatures()
    {
    }

    /// <inheritdoc />
    public bool Available => false;

    /// <inheritdoc />
    public IAlertEvaluator? CreateAlertEvaluator() => null;

    /// <inheritdoc />
    public string? FormatReport(CleanupRunReport report, bool asJson) => null;
}
