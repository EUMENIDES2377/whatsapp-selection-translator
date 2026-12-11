using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static class Verify
{
    private const string Terms = "295/80R22.5 DLA968 USD 125 50 kg FOB Qingdao";
    private static void Main(string[] args) { Test(args).GetAwaiter().GetResult(); }

    private static async Task Test(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        string path = args[0];
        if (args.Length == 2 && args[1] == "reload")
        {
            var saved = Settings.Load(path);
            Require(saved.GetKey() == "mock-key" && saved.Model == "mock-model" &&
                saved.Endpoint == "https://example.invalid/v1/chat/completions" && saved.Offline, "restart persistence");
            Console.WriteLine("PASS settings and DPAPI after separate process restart");
            return;
        }

        var settings = new Settings { Model = "mock-model",
            ProtectedKey = Settings.Encrypt("mock-key"), Endpoint = "https://example.invalid/v1/chat/completions",
            Offline = true, Python = args[1] };
        settings.Save(path);
        Require(!File.ReadAllText(Path.Combine(path, Settings.FileName)).Contains("mock-key"), "plaintext absent");
        var chinese = await Translator.Run("你好，這款 DLA968 可以發貨。", new Settings(), CancellationToken.None);
        Require(chinese.Text == "你好，这款 DLA968 可以发货。", "Chinese");
        Console.WriteLine("PASS Chinese input handled locally and simplified");

        string[] inputs = { "We can ship next week.", "Podemos enviar los neumáticos la próxima semana.", "Мы можем отправить шины на следующей неделе." };
        foreach (string sample in inputs)
        {
            string input = sample + "\n\n" + Terms;
            var result = await Translator.Run(input, new Settings { Python = args[1], Offline = true }, CancellationToken.None);
            Require(result.Text.EndsWith("\n\n" + Terms) && result.Text != input, "offline preservation");
            Console.WriteLine("PASS real offline " + result.Text.Replace("\n", " / "));
        }
        await ExpectFailure(() => Translator.Run("Bonjour, les pneus sont disponibles en stock.",
            new Settings { Python = args[1], Offline = true }, CancellationToken.None), "语言包");
        Console.WriteLine("PASS missing language package");

        var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        int port = ((IPEndPoint)socket.LocalEndpoint).Port;
        socket.Stop();
        string address = "http://127.0.0.1:" + port + "/";
        using (var server = new HttpListener())
        {
            server.Prefixes.Add(address);
            server.Start();
            settings.Endpoint = address + "v1";
            settings.Offline = false;
            string expected = "我们可以下周发货。\n\n" + Terms;
            foreach (string sample in inputs)
            {
                string input = sample + "\n\n" + Terms;
                var reply = Serve(server, input, expected, 200);
                var translated = await Translator.Run(input, settings, CancellationToken.None);
                await reply;
                Require(translated.Text == expected, "mock online text");
            }
            Console.WriteLine("PASS local mock Chat Completions for EN/ES/RU and exact trade text");
            var error = Serve(server, inputs[0], "", 401);
            await ExpectFailure(() => Translator.Run(inputs[0], settings, CancellationToken.None), "HTTP 401");
            await error;
            var corrupted = Serve(server, inputs[0] + "\n\n" + Terms, "下周发货。\n\nDLA968", 200);
            await ExpectFailure(() => Translator.Run(inputs[0] + "\n\n" + Terms, settings, CancellationToken.None), "改动");
            await corrupted;
            Console.WriteLine("PASS HTTP 401 and altered trade text");
        }
    }

    private static async Task Serve(HttpListener server, string input, string result, int status)
    {
        var context = await server.GetContextAsync();
        try
        {
            var req = context.Request;
            Require(req.HttpMethod == "POST" && req.RawUrl == "/v1/chat/completions" &&
                req.Headers["Authorization"] == "Bearer mock-key", "request and authentication");
            var json = new JavaScriptSerializer();
            using (var reader = new StreamReader(req.InputStream))
            {
                var body = json.DeserializeObject(await reader.ReadToEndAsync()) as System.Collections.Generic.Dictionary<string, object>;
                Require((string)body["model"] == "mock-model" && json.Serialize(body["messages"]).Contains(json.Serialize(input)), "request body");
            }
            context.Response.ContentType = "application/json";
            context.Response.StatusCode = status;
            var data = Encoding.UTF8.GetBytes(json.Serialize(new { choices = new[] {
                new { finish_reason = "stop", message = new { content = result } }
            }}));
            await context.Response.OutputStream.WriteAsync(data, 0, data.Length);
        }
        finally { context.Response.Close(); }
    }

    private static async Task ExpectFailure(Func<Task<Translation>> action, string reason)
    {
        try { await action(); }
        catch (ToolError e) { Require(e.Message.Contains(reason), e.Message); return; }
        throw new Exception("Missing expected failure: " + reason);
    }

    private static void Require(bool passed, string name)
    {
        if (!passed) throw new Exception(name);
    }
}
