using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace ModelManager;

record Launch(Model Model, Run Run);
record ExitInfo(int Code, string Reason);
static class Runtime
{
    static readonly HttpClient Probe = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(2) };
    static readonly HttpClient OllamaClient = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromMinutes(10) };
    public static string Url(int port) => $"http://127.0.0.1:{port}";
    public static string ExitPath(Run run) => Path.Combine(Data.RunDir(run.Id), "exit.json");
    public static string Log(Run run) => Path.Combine(Data.RunDir(run.Id), "server.log");
    public static string EngineLog(Run run) => Path.Combine(Data.RunDir(run.Id), "engine.log");

    public static int[] Listeners(int port)
    {
        int bytes = 0;
        GetExtendedTcpTable(0, ref bytes, false, 2, 3, 0);
        for (int i = 0; i < 3; i++)
        {
            var memory = Marshal.AllocHGlobal(bytes);
            try
            {
                uint result = GetExtendedTcpTable(memory, ref bytes, false, 2, 3, 0);
                if (result == 122) continue;
                if (result != 0) return [];
                int rows = Marshal.ReadInt32(memory);
                var pids = new List<int>();
                for (int row = 0; row < rows; row++)
                {
                    int offset = 4 + row * 24;
                    ushort network = (ushort)Marshal.ReadInt32(memory, offset + 8);
                    if (((network >> 8) | ((network & 255) << 8)) == port)
                        pids.Add(Marshal.ReadInt32(memory, offset + 20));
                }
                return pids.Distinct().ToArray();
            }
            finally { Marshal.FreeHGlobal(memory); }
        }
        return [];
    }
    public static string? Conflict(int port)
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            socket.ExclusiveAddressUse = true;
            socket.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, port));
            return null;
        }
        catch (SocketException)
        {
            string[] owners = Listeners(port).Select(pid =>
            {
                try { using var p = Process.GetProcessById(pid); return $"{p.ProcessName}（PID {pid}）"; }
                catch { return $"PID {pid}"; }
            }).ToArray();
            return "端口 " + port + " 不可用" + (owners.Length == 0 ? "（可能被系统保留）" : "：" + string.Join("、", owners));
        }
    }
    public static bool Alive(Run? run)
    {
        if (run == null) return false;
        using var job = Job.Open(run.Id);
        return job.Active;
    }
    public static bool Starting(Run? run) => run != null && !File.Exists(ExitPath(run)) &&
        DateTime.UtcNow - run.Started < TimeSpan.FromSeconds(12);
    public static bool Owned(Run run)
    {
        using var job = Job.Open(run.Id);
        var pids = Listeners(run.Port);
        if (!job.Valid || pids.Length == 0) return false;
        foreach (int pid in pids)
        {
            try
            {
                using var p = Process.GetProcessById(pid);
                if (!IsProcessInJob(p.Handle, job.Handle, out bool inside) || !inside) return false;
            }
            catch { return false; }
        }
        return true;
    }
    static async Task<JsonNode?> Get(int port, string path) =>
        JsonNode.Parse(await Probe.GetStringAsync(Url(port) + path));
    static bool Includes(JsonNode? node, string key, string field, string model) =>
        node?[key] is JsonArray list && list.Any(x => Data.Same(x?[field]?.ToString() ?? "", model));
    public static async Task<string> OutputSpeed(Run run)
    {
        static double Rate(JsonNode? value) =>
            value is JsonValue number && number.TryGetValue<double>(out var rate) && double.IsFinite(rate) && rate > 0 ? rate : 0;
        try
        {
            if (!Owned(run)) return "—";
            if (run.Backend == "llama-server")
            {
                var slots = await Get(run.Port, "/slots") as JsonArray;
                return LlamaSpeed(slots, Tail(Log(run), 48000));
            }
            var live = await Get(run.Port, "/status");
            if (live?["busy"]?.GetValue<bool>() == true)
            {
                var rate = Rate(live["tokens_per_s"]);
                return rate > 0 ? $"输出 {rate:F1} tok/s" : "生成中";
            }
            var summary = await Get(run.Port, "/v1/status");
            var last = Rate(summary?["last_timings"]?["predicted_per_second"]);
            return last > 0 ? $"上次输出 {last:F1} tok/s" : "空闲";
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or InvalidOperationException)
        {
            return "—";
        }
    }
    internal static string LlamaSpeed(JsonArray? slots, string log)
    {
        var active = slots?.Where(slot => slot?["is_processing"]?.GetValue<bool>() == true).ToArray() ?? [];
        if (active.Length > 0)
        {
            var generation = Regex.Matches(log, @"(?:task|\bid)\s+(\d+)\s*\|\s*n_gen\s*=\s*(\d+)[^\r\n]*?tg_3s\s*=\s*([\d.]+)\s+t/s");
            var prompts = Regex.Matches(log, @"task\s+(\d+)\s*\|\s*prompt processing,\s*n_tokens\s*=\s*(\d+),\s*progress\s*=\s*([\d.]+),[^\r\n]*?/\s*([\d.]+)\s+tokens per second");
            return string.Join("  ｜  ", active.Select(slot =>
            {
                string? taskId = slot?["id_task"]?.ToString();
                var recent = generation.LastOrDefault(match => match.Groups[1].Value == taskId);
                int generated = ((slot?["next_token"] as JsonArray)?.FirstOrDefault()?["n_decoded"] as JsonValue)?.GetValue<int>() ?? 0;
                string prefix = active.Length > 1 ? $"槽位 {slot?["id"]} " : "";
                if (recent != null || generated > 0)
                {
                    if (recent != null) generated = Math.Max(generated, int.Parse(recent.Groups[2].Value));
                    return prefix + $"输出 {generated:N0} token" +
                        (recent == null ? "" : $" · {recent.Groups[3].Value} tok/s");
                }
                var prompt = prompts.LastOrDefault(match => match.Groups[1].Value == taskId);
                int processed = slot?["n_prompt_tokens_processed"]?.GetValue<int>() ?? 0;
                if (prompt == null) return prefix + $"处理输入 {processed:N0} token";
                double progress = double.Parse(prompt.Groups[3].Value, System.Globalization.CultureInfo.InvariantCulture);
                return prefix + $"输入 {progress:P0} · {processed:N0} token · {prompt.Groups[4].Value} tok/s";
            }));
        }
        var completed = Regex.Matches(log, @"task\s+(\d+)\s*\|\s*eval time\s*=[^\r\n]*?/\s*(\d+)\s+tokens?\s*\([^\r\n]*?,\s*([\d.]+)\s+tokens per second");
        if (completed.Count == 0) return "空闲";
        var last = completed[^1];
        var input = Regex.Matches(log[..last.Index], @"task\s+(\d+)\s*\|\s*prompt eval time\s*=[^\r\n]*?/\s*(\d+)\s+tokens?")
            .LastOrDefault(match => match.Groups[1].Value == last.Groups[1].Value);
        return "上次 " + (input == null ? "" : $"输入 {int.Parse(input.Groups[2].Value):N0} · ") +
            $"输出 {int.Parse(last.Groups[2].Value):N0} token · {last.Groups[3].Value} tok/s";
    }
    public static string Tail(string path, int maxBytes)
    {
        if (!File.Exists(path)) return "";
        try
        {
            using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            file.Position = Math.Max(0, file.Length - maxBytes);
            using var reader = new StreamReader(file);
            if (file.Position > 0) reader.ReadLine();
            return reader.ReadToEnd();
        }
        catch (IOException) { return ""; }
    }
    public static async Task<string> Status(Model m)
    {
        if (m.DeletePending.Count > 0) return "卸载待重试";
        if (m.Shared)
        {
            try
            {
                if (!Includes(await Get(m.Port, "/api/tags"), "models", "name", m.Identity)) return "共享服务缺少模型";
                return Includes(await Get(m.Port, "/api/ps"), "models", "name", m.Identity) ? "已就绪" : "共享服务可用 · 未加载";
            }
            catch { return "共享服务不可达"; }
        }
        if (!m.Configured) return "待配置";
        if (m.Run is not Run run) return m.Error.Length == 0 ? "未启动" : "启动失败";
        if (!Alive(run))
        {
            if (m.Error.Length > 0) return "启动失败";
            if (Starting(run)) return "正在加载";
            var exit = Data.Read<ExitInfo>(ExitPath(run));
            if (exit?.Reason == "手动停止") return "未启动";
            return exit?.Code == 0 && m.Error.Length == 0 ? "已退出 · 查看日志" : "启动失败";
        }
        if (!Owned(run)) return "正在加载";
        try
        {
            if (run.Backend == "Ollama 独立")
                return Includes(await Get(run.Port, "/api/ps"), "models", "name", run.Model) && Owned(run) ? "已就绪" : "正在加载";
            if (run.Backend is "Strata" or "PolyStrata")
            {
                var health = await Get(run.Port, "/health");
                if (!Data.Same(health?["model"]?.ToString() ?? "", run.Model)) return "模型身份不符";
                if (health?["loaded"]?.GetValue<bool>() == false) return "正在加载";
            }
            else if (run.Backend == "自定义" && m.HealthPath != "/v1/models")
            {
                using var health = await Probe.GetAsync(Url(run.Port) + m.HealthPath, HttpCompletionOption.ResponseHeadersRead);
                if (!health.IsSuccessStatusCode) return "正在加载";
            }
            else if (!Includes(await Get(run.Port, "/v1/models"), "data", "id", run.Model))
                return "模型身份不符";
            return Owned(run) ? "已就绪" : "正在加载";
        }
        catch { return "正在加载"; }
    }
    public static async Task OllamaModel(int port, string model, bool load)
    {
        if (!Includes(await Get(port, "/api/tags"), "models", "name", model)) throw new IOException("Ollama 服务中找不到模型：" + model);
        using var response = await OllamaClient.PostAsJsonAsync(Url(port) + "/api/generate",
            new { model, stream = false, keep_alive = load ? -1 : 0 });
        if (!response.IsSuccessStatusCode)
            throw new IOException(await response.Content.ReadAsStringAsync());
    }
    public static async Task Stop(Run run)
    {
        // The stop marker covers the interval before the worker creates its job.
        Data.Write(Path.Combine(Data.RunDir(run.Id), "stop.json"), true);
        using (var job = Job.Open(run.Id, true))
        {
            if (!job.Valid) return;
            job.Terminate();
        }
        for (int i = 0; i < 80 && Alive(run); i++) await Task.Delay(50);
        if (Alive(run)) throw new IOException("实例尚未退出。");
    }
    public static void Start(Model model, Run run)
    {
        var path = Path.Combine(Data.RunDir(run.Id), "launch.json");
        Data.Write(path, new Launch(model, run));
        var start = new ProcessStartInfo(System.Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
        start.ArgumentList.Add("--worker");
        start.ArgumentList.Add(path);
        using var worker = Process.Start(start) ?? throw new IOException("无法创建后台进程。");
    }
    public static async Task Worker(string path)
    {
        var launch = Data.Read<Launch>(path)!;
        var run = launch.Run;
        var m = launch.Model;
        Job? job = null;
        try
        {
            job = Job.Create(run.Id);
            using var current = Process.GetCurrentProcess();
            job.Assign(current.Handle);
            if (File.Exists(Path.Combine(Data.RunDir(run.Id), "stop.json"))) return;
            if (Conflict(run.Port) is string conflict) throw new IOException(conflict);
            var start = new ProcessStartInfo(m.Exe)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = m.Cwd,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (var (key, value) in m.Environment) start.Environment[key] = Expand(value, run.Port);
            start.Environment["MODEL_MANAGER_PORT"] = run.Port.ToString();
            start.Environment["PYTHONUNBUFFERED"] = "1";
            if (m.Backend == "Ollama 独立")
            {
                start.ArgumentList.Add("serve");
                start.Environment["OLLAMA_HOST"] = "127.0.0.1:" + run.Port;
            }
            else
            {
                var args = m.Backend == "llama-server" && m.ContextTokens is int context
                    ? Deployments.ApplyContext(m.Args, m.Backend, context) : m.Args;
                foreach (string arg in args) start.ArgumentList.Add(Expand(arg, run.Port));
            }
            if (m.Strata)
            {
                var config = JsonNode.Parse(File.ReadAllText(m.Config))!.AsObject();
                if (m.ContextTokens is int context) Deployments.ApplyStrataContext(config, m.Backend, context);
                config["port"] = run.Port;
                config["log"] = EngineLog(run);
                var generated = Path.Combine(Data.RunDir(run.Id), "strata.json");
                Data.Write(generated, config);
                start.ArgumentList.Add("--config");
                start.ArgumentList.Add(generated);
            }
            using var log = new StreamWriter(new FileStream(Log(run), FileMode.Create, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
            using var server = Process.Start(start) ?? throw new IOException("无法启动后端。");
            void Record(object sender, DataReceivedEventArgs item)
            {
                if (item.Data == null) return;
                lock (log) log.WriteLine(item.Data);
            }
            server.OutputDataReceived += Record;
            server.ErrorDataReceived += Record;
            server.BeginOutputReadLine();
            server.BeginErrorReadLine();
            if (m.Backend == "Ollama 独立")
            {
                var deadline = DateTime.UtcNow.AddSeconds(75);
                bool responsive = false;
                while (!server.HasExited && DateTime.UtcNow < deadline)
                {
                    if (Owned(run))
                    {
                        try { responsive = (await Get(run.Port, "/api/tags"))?["models"] is JsonArray; }
                        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException) { }
                        if (responsive) break;
                    }
                    await Task.Delay(400);
                }
                if (!responsive) throw new IOException("Ollama 独立服务未能提供模型接口，请查看服务日志。");
                await OllamaModel(run.Port, run.Model, true);
            }
            await server.WaitForExitAsync();
            server.WaitForExit();
            Data.Write(ExitPath(run), new ExitInfo(server.ExitCode, "后端已退出，退出码 " + server.ExitCode));
        }
        catch (Exception e) { Data.Write(ExitPath(run), new ExitInfo(-1, e.Message)); }
        finally { job?.Dispose(); }
    }
    public static string Expand(string value, int port) => value.Replace("{port}", port.ToString(), StringComparison.OrdinalIgnoreCase);

    [DllImport("iphlpapi.dll")] static extern uint GetExtendedTcpTable(nint table, ref int length, bool order, int family, int kind, int reserved);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool IsProcessInJob(nint process, nint job, out bool result);
}

sealed class Job(nint handle) : IDisposable
{
    public nint Handle { get; } = handle;
    public bool Valid => Handle != 0;
    public bool Active
    {
        get
        {
            if (!Valid) return false;
            var info = Marshal.AllocHGlobal(48);
            try { return QueryInformationJobObject(Handle, 1, info, 48, out _) && Marshal.ReadInt32(info, 40) > 0; }
            finally { Marshal.FreeHGlobal(info); }
        }
    }
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool QueryInformationJobObject(nint job, int type, nint data, uint size, out uint used);
    static string Name(string id) => "Local\\ModelManager-" + id;
    public static Job Open(string id, bool stop = false) => new(OpenJobObject(stop ? 12u : 4u, false, Name(id)));
    public static Job Create(string id)
    {
        var job = new Job(CreateJobObject(0, Name(id)));
        if (!job.Valid) throw new Win32Exception();
        int size = IntPtr.Size == 8 ? 144 : 112;
        nint info = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.Copy(new byte[size], 0, info, size);
            Marshal.WriteInt32(info, 16, 0x2000); // JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE
            if (!SetInformationJobObject(job.Handle, 9, info, (uint)size)) throw new Win32Exception();
            return job;
        }
        catch { job.Dispose(); throw; }
        finally { Marshal.FreeHGlobal(info); }
    }
    public void Assign(nint process)
    {
        if (!AssignProcessToJobObject(Handle, process)) throw new Win32Exception();
    }
    public void Terminate()
    {
        if (!TerminateJobObject(Handle, 1)) throw new Win32Exception();
    }
    public void Dispose() { if (Valid) CloseHandle(Handle); }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern nint CreateJobObject(nint attributes, string name);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern nint OpenJobObject(uint access, bool inherit, string name);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool SetInformationJobObject(nint job, int type, nint value, uint size);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool AssignProcessToJobObject(nint job, nint process);
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool TerminateJobObject(nint job, uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(nint handle);
}


