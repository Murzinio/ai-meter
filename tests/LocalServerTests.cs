using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace AIMeter
{
    /// <summary>Local server recognition and passive refreshes over loopback HTTP.</summary>
    internal static class LocalServerTests
    {
        internal static void Register(Action<string, Action> test)
        {
            test("llama.cpp uses slots by default and passive checks omit slot detail", LlamaCppModes);
            test("llama.cpp skips slot reads without confirmed activity and slot support", LlamaCppSlotGuards);
            test("llama.cpp builds without idle sleep keep slot activity in Slots mode", LlamaCppBeforeSleep);
            test("llama.cpp collection scrapes metrics once and only when safe", LlamaCppCollection);
            test("llama.cpp router refresh leaves sleeping and unloaded workers alone", LlamaRouter);
            test("llama-swap refresh reads its llama.cpp upstream directly and passively", LlamaSwap);
            test("ComfyUI is recognised by its own interface and read without starting work", ComfyUi);
            test("A server known only by /v1/models is one entry, and says what its model gives when it states it", CommonInterface);
            test("A server found only by the common interface is shown only while it holds memory worth a model", WorthShowing);
            test("Every supported language words a server of the common interface and what it makes", Translations);
        }

        private static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }

        /// <summary>A loopback server that returns the configured response for each path, or 404.</summary>
        private sealed class Routes : IDisposable
        {
            private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
            private readonly Thread thread;
            public readonly int Port;
            public readonly List<string> Asked = new List<string>();

            public Routes(Dictionary<string, string> replies)
            {
                listener.Start();
                Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                thread = new Thread(() =>
                {
                    try
                    {
                        while (true)
                            using (var client = listener.AcceptTcpClient())
                            using (var stream = client.GetStream())
                            {
                                client.ReceiveTimeout = 3000;
                                var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                                string request = reader.ReadLine() ?? "", header;
                                while (!string.IsNullOrEmpty(header = reader.ReadLine())) { }
                                var words = request.Split(' ');
                                string path = words.Length > 1 ? words[1] : "", body;
                                lock (Asked) Asked.Add(words[0] + " " + path);
                                bool found = replies.TryGetValue(path, out body);
                                var bytes = Encoding.UTF8.GetBytes(found ? body : "{}");
                                var head = Encoding.ASCII.GetBytes("HTTP/1.1 " + (found ? "200 OK" : "404 Not Found") + "\r\nContent-Type: application/json\r\nContent-Length: "
                                    + bytes.Length.ToString(CultureInfo.InvariantCulture) + "\r\nConnection: close\r\n\r\n");
                                stream.Write(head, 0, head.Length);
                                stream.Write(bytes, 0, bytes.Length);
                            }
                    }
                    catch (SocketException) { }
                    catch (IOException) { }
                    catch (InvalidOperationException) { }   // Stopped between two requests ("not listening"), or disposed.
                });
                thread.IsBackground = true;
                thread.Start();
            }

            public void Dispose() { listener.Stop(); thread.Join(4000); }

            public void AssertAsked(params string[] expected)
            {
                lock (Asked)
                    Assert(Asked.SequenceEqual(expected.Select(path => "GET " + path)), "Unexpected requests: " + string.Join(", ", Asked));
            }
        }

        private const string LlamaProps = "{\"build_info\":\"b10519-947fd9bb\",\"model_alias\":\"tiny.gguf\",\"total_slots\":4,"
            + "\"default_generation_settings\":{\"n_ctx\":128},\"endpoint_slots\":true,\"endpoint_metrics\":true,\"is_sleeping\":false}";
        private const string LlamaMetrics = "llamacpp:requests_processing 2\nllamacpp:requests_deferred 3\nllamacpp:predicted_tokens_seconds 42.5\n";
        private const string LlamaSlots = "[{\"is_processing\":true,\"n_ctx\":128,\"n_prompt_tokens\":100},"
            + "{\"is_processing\":true,\"n_ctx\":128,\"n_past\":80,\"next_token\":[{\"n_decoded\":12}]},"
            + "{\"is_processing\":false,\"n_ctx\":128,\"n_prompt_tokens\":120}]";

        private static void LlamaCppModes()
        {
            var settings = Json.Deserialize<Settings>("{}");
            Assert(!settings.LocalPassiveMonitoring, "Settings saved before this option was added should default to Slots.");
            var provider = new LocalProvider(settings);
            using (var server = new Routes(new Dictionary<string, string> { { "/props", LlamaProps }, { "/metrics", LlamaMetrics }, { "/slots", LlamaSlots } }))
            {
                var m = provider.LlamaCpp(server.Port);
                Assert(m.MonitoringNotice == null, "A configured server should have no metrics notice.");
                Assert(m.Name == "tiny" && m.Context == 128 && m.Slots == 4, "Configured context and slot capacity should come from /props.");
                Assert(m.Busy == 2 && m.ContextUsed == 100 && Math.Abs(m.Segments.TokensPerSecond - 42.5) < 0.001, "Slots mode should report context from the fullest active slot.");
                settings.LocalPassiveMonitoring = true;
                var passive = provider.LlamaCpp(server.Port);
                Assert(passive.Busy == 2 && passive.ContextUsed == 0 && Math.Abs(passive.Segments.TokensPerSecond - 42.5) < 0.001, "Passive mode should report activity and speed.");
                Assert(Json.Deserialize<Settings>(Json.Serialize(settings)).LocalPassiveMonitoring, "Passive mode should survive a settings round trip.");
                server.AssertAsked("/props", "/metrics", "/slots", "/props", "/metrics");
            }
        }

        private static void LlamaCppSlotGuards()
        {
            var provider = new LocalProvider(Settings.Current);
            using (var server = new Routes(new Dictionary<string, string> { { "/props", LlamaProps }, { "/metrics", "llamacpp:requests_processing 0\nllamacpp:requests_deferred 3\n" } }))
            {
                Assert(provider.LlamaCpp(server.Port).Busy == 0, "A reported zero should be preserved, even with deferred requests.");
                server.AssertAsked("/props", "/metrics");
            }
            using (var server = new Routes(new Dictionary<string, string> { { "/props", LlamaProps } }))
            {
                Assert(provider.LlamaCpp(server.Port).Busy == null, "Unavailable metrics should leave the count unknown.");
                server.AssertAsked("/props", "/metrics");
            }
            using (var server = new Routes(new Dictionary<string, string> { { "/props", LlamaProps }, { "/metrics", "llamacpp:requests_processing 1.5\n" } }))
            {
                Assert(provider.LlamaCpp(server.Port).Busy == null, "A fractional reading should leave the request count unknown.");
                server.AssertAsked("/props", "/metrics");
            }
            using (var server = new Routes(new Dictionary<string, string>
            {
                { "/props", LlamaProps.Replace("\"endpoint_slots\":true", "\"endpoint_slots\":false") }, { "/metrics", LlamaMetrics },
            }))
            {
                var m = provider.LlamaCpp(server.Port);
                Assert(m.Busy == 2 && m.ContextUsed == 0, "A server with slots disabled should still report passive activity.");
                server.AssertAsked("/props", "/metrics");
            }
            foreach (var sample in new[]
            {
                new { Props = LlamaProps.Replace("\"endpoint_metrics\":true", "\"endpoint_metrics\":false"), NamedBuild = "" },
                new { Props = LlamaProps.Replace("\"endpoint_metrics\":true,", ""), NamedBuild = "" },
                new { Props = LlamaProps.Replace("b10519-947fd9bb", "b10518-abcdef0"), NamedBuild = "b10518-abcdef0" },
                new { Props = LlamaProps.Replace("b10519-947fd9bb", "b0-unknown"), NamedBuild = "b0-unknown" },
                new { Props = LlamaProps.Replace("\"build_info\":\"b10519-947fd9bb\",", ""), NamedBuild = "" },
                new { Props = LlamaProps.Replace("\"is_sleeping\":false", "\"is_sleeping\":true"), NamedBuild = "" },
            })
                using (var server = new Routes(new Dictionary<string, string> { { "/props", sample.Props }, { "/metrics", LlamaMetrics } }))
                {
                    var m = provider.LlamaCpp(server.Port);
                    Assert(m.Busy == null && m.ContextUsed == 0 && m.Slots == 4, "Activity should be unknown while slot capacity is available.");
                    if (sample.Props.Contains("\"is_sleeping\":true"))
                        Assert(m.Detail == L.T("sleeping") && m.MonitoringNotice == null, "Sleeping models should show their state without a setup notice.");
                    else
                    {
                        string notice = Ui.SegmentLines(m).Single();
                        Assert(notice.Contains("--metrics") && notice.Contains("b10519"), "The card should explain how to enable activity and context.");
                        if (sample.NamedBuild.Length == 0)
                            Assert(!notice.Contains("Running build"), "A supported or missing build should have no running-build label.");
                        else
                            Assert(notice.Contains("Running build: " + sample.NamedBuild + "."), "The notice should name " + sample.NamedBuild + ".");
                    }
                    server.AssertAsked("/props");
                }
        }

        private static void LlamaCppBeforeSleep()
        {
            var settings = Settings.Current;
            var provider = new LocalProvider(settings);
            string legacy = LlamaProps.Replace("b10519-947fd9bb", "b7491-abcdef0").Replace(",\"is_sleeping\":false", "");
            string noEndpoints = legacy.Replace(",\"endpoint_slots\":true,\"endpoint_metrics\":true", "");
            using (var server = new Routes(new Dictionary<string, string> { { "/props", noEndpoints }, { "/slots", LlamaSlots } }))
            {
                var m = provider.LlamaCpp(server.Port);
                Assert(m.MonitoringNotice == null, "Servers predating idle sleep need no metrics notice.");
                Assert(m.Busy == 2 && m.ContextUsed == 100 && m.Slots == 4, "A server that cannot sleep should report activity and context from /slots.");
                server.AssertAsked("/props", "/slots");
            }
            using (var server = new Routes(new Dictionary<string, string> { { "/props", legacy }, { "/metrics", "llamacpp:requests_processing 0\n" }, { "/slots", LlamaSlots } }))
            {
                Assert(provider.LlamaCpp(server.Port).Busy == 0, "Idle metrics should be kept.");
                server.AssertAsked("/props", "/metrics");
            }
            using (var server = new Routes(new Dictionary<string, string> { { "/props", legacy.Replace("\"endpoint_slots\":true", "\"endpoint_slots\":false") } }))
            {
                Assert(provider.LlamaCpp(server.Port).Busy == null, "Disabled slots and missing metrics should leave activity unknown.");
                server.AssertAsked("/props", "/metrics");
            }
            settings.LocalPassiveMonitoring = true;
            using (var server = new Routes(new Dictionary<string, string> { { "/props", noEndpoints }, { "/slots", LlamaSlots } }))
            {
                Assert(provider.LlamaCpp(server.Port).Busy == null, "Passive checks should not read slots.");
                server.AssertAsked("/props");
            }
        }

        private static void LlamaRouter()
        {
            const string catalog = "{\"data\":[{\"id\":\"active/model\",\"status\":{\"value\":\"loaded\"}},"
                + "{\"id\":\"asleep\",\"status\":{\"value\":\"sleeping\"}},{\"id\":\"absent\",\"status\":{\"value\":\"unloaded\"}},"
                + "{\"id\":\"starting\",\"status\":{\"value\":\"loading\"}},{\"id\":\"late\",\"status\":{\"value\":\"loaded\"}}]}";
            const string active = "?model=active%2Fmodel&autoload=false";
            const string late = "?model=late&autoload=false";
            using (var server = new Routes(new Dictionary<string, string>
            {
                { "/models", catalog }, { "/props" + active, LlamaProps }, { "/metrics" + active, LlamaMetrics }, { "/slots" + active, LlamaSlots },
                { "/props" + late, LlamaProps.Replace("\"is_sleeping\":false", "\"is_sleeping\":true") },
            }))
            {
                var models = new LocalProvider(Settings.Current).LlamaRouter(server.Port);
                Assert(models.Select(m => m.Name).SequenceEqual(new[] { "active/model", "asleep", "starting", "late" }), "The router catalog should omit the unloaded model.");
                Assert(models[0].Busy == 2 && models[0].ContextUsed == 100 && models[1].Detail == L.T("sleeping") && models[1].Busy == null
                    && models[2].Detail == L.T("loading") && models[3].Detail == L.T("sleeping") && models[3].Busy == null,
                    "The router should retain activity and model state even if a worker sleeps between catalog and properties reads.");
                server.AssertAsked("/models", "/props" + active, "/metrics" + active, "/slots" + active, "/props" + late);
            }
        }

        private static void LlamaCppCollection()
        {
            Settings.Current.LocalPassiveMonitoring = true;
            string beforeSleep = LlamaProps.Replace("b10519-947fd9bb", "b7491-abcdef0").Replace(",\"is_sleeping\":false", "");
            var cases = new[]
            {
                new { Props = LlamaProps, Metrics = true },
                new { Props = LlamaProps.Replace("\"is_sleeping\":false", "\"is_sleeping\":true"), Metrics = false },
                new { Props = LlamaProps.Replace("b10519-947fd9bb", "b10518-abcdef0"), Metrics = false },
                new { Props = beforeSleep, Metrics = true },
                new { Props = beforeSleep.Replace("b7491-abcdef0", "b0-unknown"), Metrics = false },
            };
            string[] discovery = { "/", "/api/extra/version", "/lmstudio-greeting", "/", "/running", "/props" };
            using (var process = Process.GetCurrentProcess())
                foreach (var sample in cases)
                    using (var server = new Routes(new Dictionary<string, string> { { "/props", sample.Props }, { "/metrics", LlamaMetrics } }))
                    {
                        var probe = new Probe(Settings.Current);
                        probe.Procs[(uint)process.Id] = "llama-server.exe";
                        var provider = new LocalProvider(Settings.Current);
                        var model = provider.Collect(probe).Models.Single(m => m.Port == server.Port);
                        Assert(sample.Metrics ? model.Busy == 2 && Math.Abs(model.Segments.TokensPerSecond - 42.5) < 0.001
                            : model.Busy == null && model.Segments == null, "The collection did not respect metric availability.");
                        string[] refresh = sample.Metrics ? new[] { "/props", "/metrics" } : new[] { "/props" };
                        provider.Collect(probe);
                        server.AssertAsked(discovery.Concat(refresh).Concat(refresh).ToArray());
                    }
        }

        private static void LlamaSwap()
        {
            Settings.Current.LocalPassiveMonitoring = true;
            using (var worker = new Routes(new Dictionary<string, string> { { "/props", LlamaProps }, { "/metrics", LlamaMetrics } }))
            using (var swap = new Routes(new Dictionary<string, string>
            {
                { "/running", "{\"running\":[{\"model\":\"tiny\",\"state\":\"ready\",\"proxy\":\"http://127.0.0.1:" + worker.Port + "\"}]}" },
            }))
            {
                var provider = new LocalProvider(Settings.Current);
                Assert(provider.LlamaSwap(swap.Port).Single().Busy == 2, "llama-swap should use its upstream's passive metrics.");
                // Discovery runs only once. Subsequent refreshes go straight to the upstream's safe endpoints.
                lock (worker.Asked)
                {
                    Assert(!worker.Asked.Any(path => path.StartsWith("GET /slots", StringComparison.Ordinal)), "Upstream discovery queried slots.");
                    worker.Asked.Clear();
                }
                Assert(provider.LlamaSwap(swap.Port).Single().Busy == 2, "llama-swap lost upstream activity on refresh.");
                swap.AssertAsked("/running", "/running");
                worker.AssertAsked("/props", "/metrics");
            }
        }

        // The keys ComfyUI's server.py writes for GET /system_stats, with the values of an 8 GB card holding 5 GiB.
        private const string SystemStats = "{\"system\":{\"os\":\"posix\",\"ram_total\":16769007616,\"ram_free\":9000000000,\"comfyui_version\":\"0.3.75\",\"python_version\":\"3.12.3\",\"argv\":[\"main.py\",\"--listen\"]},"
            + "\"devices\":[{\"name\":\"cuda:0 NVIDIA GeForce RTX\",\"type\":\"cuda\",\"index\":0,\"vram_total\":8546942976,\"vram_free\":2100000000,\"torch_vram_total\":5368709120,\"torch_vram_free\":400000000}]}";

        private static void ComfyUi()
        {
            using (var server = new Routes(new Dictionary<string, string> { { "/system_stats", SystemStats }, { "/prompt", "{\"exec_info\":{\"queue_remaining\":2}}" } }))
            {
                Assert(LocalProvider.Identify(server.Port) == "comfyui", "ComfyUI was not recognised by /system_stats.");
                var m = LocalProvider.ComfyUi(server.Port).Single();
                Assert(m.Name == "ComfyUI" && m.Detail == "0.3.75" && m.Port == server.Port && !m.Generic, "ComfyUI's entry is not the server with its version.");
                Assert(m.Vram == 5368709120 && m.VramOrigin == MemoryOrigin.Reported, "The video memory PyTorch holds was not read as reported.");
                Assert(m.Busy == 2 && m.Context == 0 && m.Slots == 0, "The queue was not read, or a context was made up for a server that has none.");
                Assert(LocalProvider.WorthShowing(m), "A server known by its own interface was hidden for holding little memory.");
                lock (server.Asked) Assert(server.Asked.All(a => a.StartsWith("GET ", StringComparison.Ordinal)), "A request other than GET was sent: " + string.Join(", ", server.Asked));
            }
            // An idle ComfyUI on a PC without a card: no devices, an empty queue.
            using (var server = new Routes(new Dictionary<string, string> { { "/system_stats", "{\"system\":{\"comfyui_version\":\"0.3.75\"},\"devices\":[]}" } }))
            {
                var m = LocalProvider.ComfyUi(server.Port).Single();
                Assert(m.Vram == 0 && m.VramOrigin == MemoryOrigin.Unknown && m.Busy == 0, "An idle ComfyUI gave figures it does not report.");
            }
            // Another program with a /system_stats of its own is not ComfyUI.
            using (var server = new Routes(new Dictionary<string, string> { { "/system_stats", "{\"system\":{\"os\":\"linux\"}}" } }))
                Assert(LocalProvider.Identify(server.Port) == null && LocalProvider.ComfyUi(server.Port) == null, "A foreign /system_stats was read as ComfyUI's.");
        }

        private static void CommonInterface()
        {
            const string image = "{\"object\":\"list\",\"data\":[{\"id\":\"flux-dev\",\"object\":\"model\",\"owned_by\":\"someone\",\"architecture\":{\"input_modalities\":[\"text\"],\"output_modalities\":[\"image\"]}}]}";
            using (var server = new Routes(new Dictionary<string, string> { { "/v1/models", image } }))
            {
                Assert(LocalProvider.Identify(server.Port) == "openai", "A server answering only /v1/models was not recognised by it.");
                var m = LocalProvider.OpenAiCompatible(server.Port).Single();
                Assert(m.Name == "flux-dev" && m.Makes == "image" && m.Generic && m.Port == server.Port, "The one model of the server was not read with what it gives.");
                m.Server = LocalProvider.ServerName("openai");
                m.Where = "Windows";
                Assert(Ui.LocalFacts(m).SequenceEqual(new[] { "OpenAI-compatible", "images" }), "The facts do not say what the model gives: " + string.Join(" · ", Ui.LocalFacts(m)));
            }
            // Several models listed (what it can serve, not what is loaded): one entry, named by the caller after the program.
            const string many = "{\"data\":[{\"id\":\"a\",\"context_length\":8192},{\"id\":\"b\",\"architecture\":{\"output_modalities\":[\"audio\"]}}]}";
            using (var server = new Routes(new Dictionary<string, string> { { "/v1/models", many } }))
            {
                var m = LocalProvider.OpenAiCompatible(server.Port).Single();
                Assert(m.Name == null && m.Makes == null && m.Context == 0, "A server listing several models was named after one of them.");
            }
            using (var server = new Routes(new Dictionary<string, string> { { "/v1/models", "{\"data\":[{\"id\":\"chat\",\"max_model_len\":32768}]}" } }))
            {
                var m = LocalProvider.OpenAiCompatible(server.Port).Single();
                Assert(m.Name == "chat" && m.Makes == null && m.Context == 32768, "A text model's context was not read, or it was said to give something else.");
            }
            // A known engine keeps its own kind: vLLM also answers /v1/models.
            using (var server = new Routes(new Dictionary<string, string> { { "/v1/models", "{\"data\":[{\"id\":\"x\",\"owned_by\":\"vllm\"}]}" } }))
                Assert(LocalProvider.Identify(server.Port) == "vllm", "A server AI Meter knows was taken for an unknown one.");
            // A port that speaks HTTP and has none of the interfaces is no model server.
            using (var server = new Routes(new Dictionary<string, string>()))
                Assert(LocalProvider.Identify(server.Port) == null && LocalProvider.OpenAiCompatible(server.Port) == null, "A server without /v1/models was recognised.");

            Assert(LocalProvider.Output(Json.ParseAny("{\"architecture\":{\"output_modalities\":[\"text\",\"audio\"]}}")) == "audio"
                && LocalProvider.Output(Json.ParseAny("{\"architecture\":{\"output_modalities\":[\"text\"]}}")) == null
                && LocalProvider.Output(Json.ParseAny("{\"architecture\":{\"modality\":\"text->image\"}}")) == null && LocalProvider.Output(null) == null,
                "What a model gives was read from something other than its stated outputs.");
        }

        private static void WorthShowing()
        {
            long gb = 1L << 30;
            Func<string, long, long, LocalModel> generic = (where, ram, vram) => new LocalModel { Name = "x", Where = where, Ram = ram, Vram = vram, Generic = true };
            Assert(!LocalProvider.WorthShowing(generic("Windows", 200L << 20, 0)), "A proxy holding 200 MB was shown as a local model.");
            Assert(LocalProvider.WorthShowing(generic("Windows", 200L << 20, 6 * gb)) && LocalProvider.WorthShowing(generic("Windows", 3 * gb, 0)), "A server holding a model was hidden.");
            Assert(!LocalProvider.WorthShowing(generic("Windows", 0, 0)), "A server whose process was not found was shown.");
            // In WSL the video memory of the whole machine would go to it: only its own system memory counts.
            Assert(!LocalProvider.WorthShowing(generic("WSL", 200L << 20, 6 * gb)) && LocalProvider.WorthShowing(generic("WSL", 2 * gb, 0)), "In WSL video memory that is not the server's own made it a model.");
            Assert(LocalProvider.WorthAModel == gb && LocalProvider.WorthShowing(generic("Windows", gb, 0)) && !LocalProvider.WorthShowing(generic("Windows", gb - 1, 0)), "The bound is not a gigabyte.");
            Assert(LocalProvider.WorthShowing(new LocalModel { Name = "y", Where = "Windows" }), "A server known by its own interface needs memory to be shown.");
        }

        private static void Translations()
        {
            try
            {
                foreach (var lang in new[] { "it", "es", "fr", "de", "pt" })
                {
                    L.Init(lang);
                    foreach (var key in new[] { "OpenAI-compatible", "images",
                        "To see activity and context usage, start llama-server b10519 or later with --metrics.",
                        "Running build: {0}." }) Assert(L.T(key) != key, "Missing translation for " + lang + ": " + key);
                }
            }
            finally { L.Init("en"); }
        }
    }
}
