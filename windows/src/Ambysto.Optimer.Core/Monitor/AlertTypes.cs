using System;

namespace Ambysto.Optimer.Core.Monitor;

public enum AlertKind { MemoryPressureCritical, LowDiskSpace, HeavyAppMemory }

public sealed record TriggeredAlert(AlertKind Kind, string Title, string Body, DateTimeOffset TriggeredAtUtc);
