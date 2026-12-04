using System.Diagnostics;
using CULauncher.Core.Models;

namespace CULauncher.Core.Services;

/// <summary>启动游戏并盯着它：能起来就算过，卡住（无响应）就报出来。</summary>
public static class LaunchWatchdog
{
    public sealed class Result
    {
        public bool Started { get; init; }
        public bool Responded { get; init; }
        public bool ExitedEarly { get; init; }
        public bool Hung { get; init; }
        public int Seconds { get; init; }
        public string Message { get; init; } = "";

        public string Summary
        {
            get
            {
                if (!Started) return "没启动起来：" + Message;
                if (ExitedEarly) return "游戏启动后很快退出了（" + Message + "）";
                if (Hung) return $"启动 {Seconds} 秒后仍然无响应，判定卡死。";
                if (Responded) return $"启动正常（{Seconds} 秒内进入可响应状态）。";
                return Message;
            }
        }
    }

    /// <summary>启动游戏并观察 <paramref name="timeoutSeconds"/> 秒；<paramref name="killIfHung"/> 为真时卡死会结束进程。</summary>
    public static async Task<Result> LaunchAndWatchAsync(
        GameInstance inst,
        bool viaSteam,
        int timeoutSeconds = 60,
        bool killIfHung = false,
        IProgress<(int seconds, string state)>? progress = null,
        CancellationToken ct = default)
    {
        var ok = false;
        string msg = "";
        try
        {
            if (viaSteam && inst.AppId != 0)
            {
                Process.Start(new ProcessStartInfo("steam://rungameid/" + inst.AppId) { UseShellExecute = true });
                msg = "通过 Steam 启动";
            }
            else
            {
                Process.Start(new ProcessStartInfo(inst.ExePath) { WorkingDirectory = inst.Root, UseShellExecute = true });
                msg = "直接启动 exe";
            }
            ok = true;
        }
        catch (Exception ex)
        {
            return new Result { Started = false, Message = ex.Message };
        }

        var sw = Stopwatch.StartNew();
        var sawProcess = false;
        var lastResponding = false;
        Process? proc = null;

        while (sw.Elapsed.TotalSeconds < timeoutSeconds)
        {
            await Task.Delay(1500, ct);
            ct.ThrowIfCancellationRequested();

            if (proc is null || proc.HasExited)
            {
                proc = Process.GetProcessesByName("CasualtiesUnknown").FirstOrDefault();
                if (proc is null)
                {
                    if (sawProcess)
                        return new Result { Started = true, ExitedEarly = true, Seconds = (int)sw.Elapsed.TotalSeconds, Message = "进程已退出" };
                    progress?.Report(((int)sw.Elapsed.TotalSeconds, "等待进程出现…"));
                    continue;
                }
            }

            sawProcess = true;
            bool responding;
            try { responding = proc.Responding; }
            catch { responding = true; }
            lastResponding = responding;

            var sec = (int)sw.Elapsed.TotalSeconds;
            progress?.Report((sec, responding ? "游戏在跑，窗口可响应" : "窗口无响应（可能正在加载）"));

            if (responding && sec >= 6)
            {
                return new Result
                {
                    Started = true, Responded = true, Seconds = sec,
                    Message = msg + "，窗口已响应"
                };
            }
        }

        if (killIfHung && proc is not null)
        {
            try { proc.Kill(true); } catch { }
        }

        return new Result
        {
            Started = ok,
            Hung = !lastResponding,
            Responded = lastResponding,
            Seconds = (int)sw.Elapsed.TotalSeconds,
            Message = lastResponding ? "启动耗时较长但没判定为卡死" : "超过等待时间窗口仍无响应"
        };
    }
}
