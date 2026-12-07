using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace ModelManager;

static class Verification
{
    public static async Task Run(string mode)
    {
        var report = Path.Combine(Data.Home, mode + ".txt");
        Directory.CreateDirectory(Data.Home);
        var runs = new List<Run>();
        var reportLock = new object();
        void Record(string line)
        {
            lock (reportLock) File.AppendAllText(report, line + System.Environment.NewLine);
        }
        void Assert(bool ok, string label)
        {
            if (!ok) throw new InvalidOperationException(label);
            Record("PASS " + label);
        }
        int Port() => Enumerable.Range(29110, 400).First(p => runs.All(r => r.Port != p) && Runtime.Conflict(p) == null);
        void Start(Model model, int port)
        {
            Deployments.Validate(model);
            var run = new Run(Guid.NewGuid().ToString("N"), port, model.Identity, model.Backend, DateTime.UtcNow);
            runs.Add(run);
            model.Run = run;
            Runtime.Start(model, run);
        }
        async Task Ready(Model model, int seconds)
        {
            var end = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < end)
            {
                var state = await Runtime.Status(model);
                if (state == "已就绪")
                {
                    Assert(Runtime.Owned(model.Run!), model.Name + " verified API identity and listener ownership on " + model.Run!.Port);
                    return;
                }
                if (state is "启动失败" or "已退出 · 查看日志" or "模型身份不符") break;
                await Task.Delay(350);
            }
            throw new IOException($"Readiness failed for {model.Name}. Run logs: {Data.RunDir(model.Run!.Id)}. "
                + (Data.Read<ExitInfo>(Runtime.ExitPath(model.Run))?.Reason ?? ""));
        }
        try
        {
            if (mode == "ollama")
            {
                var independent = new Model { Name = "Ollama isolated test", Identity = "stories-test:latest",
                    Backend = "Ollama 独立", Exe = @"D:\Ollama\ollama.exe", Cwd = @"D:\Ollama" };
                independent.Environment["OLLAMA_MODELS"] =
                    System.Environment.GetEnvironmentVariable("MODEL_MANAGER_TEST_OLLAMA")!;
                Start(independent, Port());
                await Ready(independent, 75);
                var shared = new Model { Backend = "Ollama 共享", Identity = independent.Identity, Port = independent.Run!.Port };
                Assert(await Runtime.Status(shared) == "已就绪", "shared Ollama detects a loaded model");
                await Runtime.OllamaModel(shared.Port, shared.Identity, false);
                for (int attempt = 0; attempt < 10 && await Runtime.Status(shared) == "已就绪"; attempt++) await Task.Delay(250);
                Assert(await Runtime.Status(shared) == "共享服务可用 · 未加载" && Runtime.Owned(independent.Run),
                    "unload keeps the Ollama service listening");
                await Runtime.OllamaModel(shared.Port, shared.Identity, true);
                Assert(await Runtime.Status(shared) == "已就绪", "shared Ollama loads the selected model");
                await Runtime.Stop(independent.Run);
                Assert(!Runtime.Alive(independent.Run), "independent Ollama can stop its own service");
                return;
            }
            if (mode.StartsWith("local-"))
            {
                var model = Deployments.Local().Single(m => m.Id == mode);
                Start(model, Port());
                await Ready(model, 100);
                return;
            }
            string example = System.Environment.GetEnvironmentVariable("MODEL_MANAGER_TEST_GGUF")!;
            string download = Path.Combine(Data.Home, "download");
            Directory.CreateDirectory(download);
            string source = Path.Combine(download, Path.GetFileName(example));
            File.Copy(example, source, true);
            string root = System.Environment.GetEnvironmentVariable("MODEL_MANAGER_TEST_IMPORT_ROOT") ?? Path.Combine(Data.Home, "library");
            string destination = Path.Combine(root, "stories");
            var targets = new[] { Path.Combine(destination, Path.GetFileName(source)) };
            var a = Deployments.GenericLlama([source], targets) ?? throw new IOException("Fixture is missing or llama-server unavailable.");
            a.Args = [..a.Args.Select(arg => arg == "4096" ? "256" : arg), "--n-gpu-layers", "0", "--threads", "2"];
            int oldPort = Port();
            a.Port = oldPort;
            Models.Copy(a, [source], destination, false, default, null);
            Data.Write(Data.Db, new Catalog { Library = Path.GetDirectoryName(destination)!, Models = [a] });
            Assert(File.Exists(source), "source preserved before committing cleanup");
            Assert(Models.CleanSource(a.Cleanup.Single(), default) == null && !File.Exists(source) && File.Exists(targets[0]),
                "import verified, committed and source removed");
            a.Cleanup.Clear();
            string incomplete = Path.Combine(download, "incomplete-00001-of-00002.gguf");
            File.Copy(example, incomplete);
            Assert(Models.MissingShards([incomplete]) is [var missing] && missing.EndsWith("00002-of-00002.gguf"),
                "missing shard identified");
            try { Models.Copy(new Model(), [incomplete], destination + "-missing", false, default, null); }
            catch (IOException) { }
            Assert(File.Exists(incomplete) && !Directory.Exists(destination + "-missing"), "missing shard import preserves source");
            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                try { Models.Copy(new(), [targets[0]], destination + "-cancel", false, cancellation.Token, null); }
                catch (OperationCanceledException) { }
            }
            Assert(File.Exists(targets[0]) && !Directory.Exists(destination + "-cancel"), "cancellation preserves original");
            var b = Data.Clone(a);
            b.Id = Guid.NewGuid().ToString("N");
            b.Name = "parallel";
            Start(a, oldPort);
            b.Port = Port();
            Start(b, b.Port);
            await Task.WhenAll(Ready(a, 35), Ready(b, 35));
            Data.Write(Data.Db, new Catalog { Models = [a, b] });
            a = Data.Read<Catalog>(Data.Db)!.Models.First();
            Assert(Runtime.Alive(a.Run), "persisted run can be reattached using the named job");
            using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
            async Task Generate(Model model)
            {
                using var response = await client.PostAsJsonAsync(Runtime.Url(model.Run!.Port) + "/completion",
                    new { prompt = "Once upon a time", n_predict = 5, temperature = 0 });
                var result = JsonNode.Parse(await response.Content.ReadAsStringAsync());
                Assert(response.IsSuccessStatusCode && result?["content"]?.ToString().Length > 0, model.Name + " generates real text");
            }
            await Generate(a);
            await Generate(b);
            using (var occupied = new TcpListener(System.Net.IPAddress.Loopback, Port()))
            {
                occupied.Start();
                int blocked = ((System.Net.IPEndPoint)occupied.LocalEndpoint).Port;
                Assert(Runtime.Conflict(blocked)?.Contains(System.Environment.ProcessId.ToString()) == true, "occupied port reports owner PID");
            }
            await Runtime.Stop(a.Run!);
            Assert(!Runtime.Alive(a.Run), "stop only the selected instance");
            await Generate(b);
            a.Port = Port();
            a.ContextTokens = 512;
            Start(a, a.Port);
            await Ready(a, 35);
            await Generate(a);
            var modelInfo = await client.GetFromJsonAsync<JsonNode>(Runtime.Url(a.Run!.Port) + "/v1/models");
            Assert(modelInfo?["data"]?[0]?["meta"]?["n_ctx"]?.GetValue<int>() == 512, "llama API reports the applied context size");
            var strataConfig = JsonNode.Parse("""{"args":["--max-context","65536","--gpu","0"],"args_written":["--max-context","65536"]}""")!.AsObject();
            Deployments.ApplyStrataContext(strataConfig, "Strata", 32768);
            Assert(strataConfig["args"]!.ToJsonString() == """["--gpu","0","--max-context","32768"]"""
                && strataConfig["args_written"]!.ToJsonString() == """["--max-context","32768"]""",
                "Strata launch copy carries the new context and preserves other arguments");
            await Runtime.Stop(a.Run!);
            var saved = new Catalog { Models = [a, b] };
            Assert(MainWindow.IsReferenced(saved.Models, targets[0], a), "shared weight protected by other deployment");
            saved.Models.Remove(a);
            await Generate(b);
            await Runtime.Stop(b.Run!);
            Assert(!MainWindow.IsReferenced(saved.Models, targets[0], b), "exclusive file eligible for deletion");
            File.Delete(targets[0]);
            Assert(!File.Exists(targets[0]), "exclusive file released");
        }
        catch (Exception e) { Record("FAIL " + e); System.Environment.ExitCode = 1; }
        finally
        {
            foreach (var run in runs)
                try { await Runtime.Stop(run); } catch (Exception e) { Record("FAIL stopping " + run.Id + " " + e.Message); }
        }
    }
}
