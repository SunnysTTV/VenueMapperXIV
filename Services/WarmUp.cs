using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Dalamud.Plugin.Services;

namespace VenueMapper.Services;

public static class WarmUp
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

    public static void Start(IPluginLog log, CancellationToken token)
    {
        var thread = new Thread(() => Run(log, token))
        {
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
            Name = "VenueMapper warm-up",
        };
        thread.Start();
    }

    private static void Run(IPluginLog log, CancellationToken token)
    {
        try
        {
            if (token.WaitHandle.WaitOne(TimeSpan.FromSeconds(3))) return;
            var watch = Stopwatch.StartNew();
            var count = 0;
            foreach (var type in typeof(WarmUp).Assembly.GetTypes())
            {
                if (token.IsCancellationRequested) return;
                if (type.ContainsGenericParameters) continue;
                foreach (var method in type.GetMethods(All))
                    if (Prepare(method)) count++;
                foreach (var ctor in type.GetConstructors(All))
                    if (Prepare(ctor)) count++;
            }
            log.Debug($"[VenueMapper] Warm-up prepared {count} methods in {watch.ElapsedMilliseconds} ms");
        }
        catch (Exception ex)
        {
            log.Debug($"[VenueMapper] Warm-up stopped: {ex.Message}");
        }
    }

    private static bool Prepare(MethodBase method)
    {
        if (method.IsAbstract || method.ContainsGenericParameters) return false;
        if ((method.MethodImplementationFlags & MethodImplAttributes.InternalCall) != 0) return false;
        try
        {
            if (method.GetMethodBody() == null) return false;
            RuntimeHelpers.PrepareMethod(method.MethodHandle);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
