using EkosLive.Core;
using NINA.Core.Utility;

namespace EkosLive.Plugin;

/// <summary>Writes the core's log lines to NINA's log, marked "EkosLive".</summary>
public sealed class NinaLog : ILog
{
    public void Debug(string message) => Logger.Debug($"EkosLive: {message}");
    public void Info(string message) => Logger.Info($"EkosLive: {message}");
    public void Warn(string message) => Logger.Warning($"EkosLive: {message}");
    public void Error(string message) => Logger.Error($"EkosLive: {message}");
}
