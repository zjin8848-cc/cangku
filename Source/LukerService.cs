using System.Diagnostics;

namespace ModelManager;

static class LukerService
{
    public static async Task<string> Stop()
    {
        // The legacy launcher passes a relative script path. Its parent command
        // identifies the service. Also accept the absolute path in newer launches.
        const string script = """
            $ErrorActionPreference = 'Stop'
            $owners = @(Get-NetTCPConnection -State Listen -LocalPort 8001 -ErrorAction SilentlyContinue |
                Select-Object -ExpandProperty OwningProcess -Unique)
            if ($owners.Count -eq 0) { exit 2 }
            if ($owners.Count -ne 1) { exit 3 }
            $owner = $owners[0]
            try { $process = Get-Process -Id $owner -ErrorAction Stop } catch { exit 2 }
            try {
                $null = $process.Handle
                $node = Get-CimInstance Win32_Process -Filter "ProcessId = $owner"
                if ($process.HasExited) { exit 2 }
                if ($node.Name -ine 'node.exe') { exit 3 }
                $absolute = $node.CommandLine -match '(?:^|\s)"?F:\\Luker\\server\.js"?\s+--port\s+8001\s*$'
                $legacy = $node.CommandLine -match '(?:^|\s)"?server\.js"?\s+--port\s+8001\s*$'
                if (!$absolute) {
                    if (!$legacy) { exit 3 }
                    $parent = Get-CimInstance Win32_Process -Filter "ProcessId = $($node.ParentProcessId)"
                    if ($parent.Name -ine 'cmd.exe' -or $parent.CreationDate -gt $node.CreationDate -or
                        $parent.CommandLine -notmatch '(?:^|\s)"*F:\\Luker\\Start-Local\.cmd["\s]*$') { exit 3 }
                }
                if (!$process.HasExited) { $process.Kill() }
                if (!$process.WaitForExit(5000)) { exit 4 }
            } finally { $process.Dispose() }
            """;
        var command = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        command.ArgumentList.Add("-NoProfile");
        command.ArgumentList.Add("-NonInteractive");
        command.ArgumentList.Add("-EncodedCommand");
        command.ArgumentList.Add(Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script)));
        using var worker = Process.Start(command) ?? throw new IOException("无法检查 Luker 后台。");
        await worker.WaitForExitAsync();
        return worker.ExitCode switch
        {
            0 => "Luker 后台已关闭。再次点击「启动 / 打开 Luker」会启动新进程。",
            2 => "Luker 当前未监听 8001 端口。",
            3 => "无法确认 8001 端口上的进程是这套 Luker，未关闭任何进程。",
            _ => throw new IOException("关闭 Luker 失败，请检查后台启动窗口。"),
        };
    }
}
