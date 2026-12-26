using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RevitMcp
{
    [Autodesk.Revit.Attributes.Transaction(Autodesk.Revit.Attributes.TransactionMode.Manual)]
    public class ToggleCommand : IExternalCommand
    {
        public Result Execute(ExternalCommandData d, ref string msg, Autodesk.Revit.DB.ElementSet es)
        {
            var r = App.IsRunning ? App.Stop() : App.Start();
            TaskDialog.Show("Revit MCP", "Server " + r);
            return Result.Succeeded;
        }
    }

    public class App : IExternalApplication
    {
        static TcpListener _listener;
        public static bool IsRunning => _listener != null;
        static ExternalEvent _event;
        static readonly ConcurrentQueue<Job> Jobs = new ConcurrentQueue<Job>();

        class Job { public string Method; public JObject Params; public TaskCompletionSource<JToken> Done = new TaskCompletionSource<JToken>(); }

        class Handler : IExternalEventHandler
        {
            public void Execute(UIApplication app)
            {
                while (Jobs.TryDequeue(out var job))
                {
                    try { job.Done.SetResult(Commands.Run(app, job.Method, job.Params)); }
                    catch (Exception e) { job.Done.SetException(e); }
                }
            }
            public string GetName() => "RevitMcpHandler";
        }

        public Result OnStartup(UIControlledApplication a)
        {
            _event = ExternalEvent.Create(new Handler());
            var panel = a.CreateRibbonPanel("Revit MCP");
            panel.AddItem(new PushButtonData("McpToggle", "MCP Server\nStart/Stop", System.Reflection.Assembly.GetExecutingAssembly().Location, typeof(ToggleCommand).FullName));
            if (Environment.GetEnvironmentVariable("REVIT_MCP_AUTOSTART") != "0") Start();
            return Result.Succeeded;
        }

        public static string Start()
        {
            if (_listener != null) return "already running";
            int port = int.TryParse(Environment.GetEnvironmentVariable("REVIT_PORT"), out var pp) ? pp : 8080;
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            Task.Run(AcceptLoop);
            return "started on port " + port;
        }

        public static string Stop() { _listener?.Stop(); _listener = null; return "stopped"; }

        public Result OnShutdown(UIControlledApplication a) { Stop(); return Result.Succeeded; }

        static async Task AcceptLoop()
        {
            while (true)
            {
                TcpClient c;
                try { c = await _listener.AcceptTcpClientAsync(); } catch { return; }
                _ = Task.Run(() => Serve(c));
            }
        }

        static async Task Serve(TcpClient c)
        {
            using (c)
            using (var s = c.GetStream())
            using (var r = new StreamReader(s, Encoding.UTF8))
            using (var w = new StreamWriter(s, new UTF8Encoding(false)) { AutoFlush = true })
            {
                var resp = new JObject();
                try
                {
                    var req = JObject.Parse(await r.ReadLineAsync());
                    resp["id"] = req["id"];
                    var job = new Job { Method = (string)req["method"], Params = (JObject)req["params"] ?? new JObject() };
                    Jobs.Enqueue(job);
                    _event.Raise();
                    resp["result"] = await job.Done.Task;
                }
                catch (Exception e) { resp["error"] = e.Message; }
                await w.WriteLineAsync(resp.ToString(Newtonsoft.Json.Formatting.None));
            }
        }
    }
}
