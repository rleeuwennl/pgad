//test
using System;
using System.Threading;
using System.Net.Http;
using System.Threading.Tasks;
using System.Net;
using System.Net.Http.Headers;
using Newtonsoft.Json.Linq;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Web;

// see: https://docs.microsoft.com/en-us/aspnet/web-api/overview/advanced/http-message-handlers
public class RequestHandler : DelegatingHandler
{
    private int vistitors = 0;
    // Simple in-memory token store (valid tokens)
    private static HashSet<string> validTokens = new HashSet<string>();
    private static readonly string ADMIN_USERNAME = "pgad";
    private static readonly string ADMIN_PASSWORD = ServerConfig.Get("admin_password");


    public RequestHandler()
    {

    }

    /// <summary>
    /// Check if request has valid authorization token
    /// </summary>
    private bool IsAuthorized(HttpRequestMessage request)
    {
        IEnumerable<string> authHeaders;
        if (request.Headers.TryGetValues("X-Auth-Token", out authHeaders))
        {
            var token = authHeaders.FirstOrDefault();
            return !string.IsNullOrEmpty(token) && validTokens.Contains(token);
        }
        return false;
    }

    private HttpResponseMessage GetHtml(string filename)
    {
        if (!System.IO.File.Exists(filename))
        {
            return null;
        }

        string result = System.IO.File.ReadAllText(filename);
        result = result.Replace("[visitors]", string.Format("{0:000000}", vistitors));

        HttpResponseMessage response = new HttpResponseMessage();
        response.Content = new StringContent(result);
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("text/html");
        response.StatusCode = HttpStatusCode.OK;
        return response;
    }

    private string CreateDefaultLiturgieJson()
    {
        var jsonObject = new JObject
        {
            { "youtubeInsluit", "" },
            { "pdfFile", "" }
        };
        return jsonObject.ToString(Newtonsoft.Json.Formatting.Indented);
    }

    private async Task<HttpResponseMessage> GetFile(string file, string mime)
    {

        file = @"c:/pgad" + file;

        if (!System.IO.File.Exists(file))
        {
            // Create default JSON for liturgie files if they don't exist
            if (Path.GetExtension(file) == ".json" && file.Contains("liturgie"))
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    var defaultJson = CreateDefaultLiturgieJson();
                    File.WriteAllText(file, defaultJson);
                    Console.WriteLine("Created default liturgie JSON: " + file);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Error creating default JSON: " + ex.Message);
                    return null;
                }
            }
            else
            {
                //return null;
            }
        }

        if (Path.GetExtension(file) == ".html")
        {
            return GetHtml(file);
        }

        HttpResponseMessage response = new HttpResponseMessage();
        byte[] buffer = File.ReadAllBytes(file);
        response.Content = new StreamContent(new MemoryStream(buffer));
        response.Content.Headers.ContentType = new MediaTypeHeaderValue(mime);
        response.StatusCode = HttpStatusCode.OK;
        response.Content.Headers.ContentLength = buffer.Length;
        return response;
    }

    private Task<HttpResponseMessage> RemovePdf(HttpRequestMessage request)
    {
        if (!IsAuthorized(request))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        }

        try
        {
            var json = request.Content.ReadAsStringAsync().Result;
            var jsonObj = JObject.Parse(json);
            var filename = jsonObj["filename"]?.ToString();

            if (!string.IsNullOrEmpty(filename))
            {
                var jsonFilename = filename.Replace(".html", ".json");
                var jsonPath = @"c:/pgad/liturgie/json/" + jsonFilename;

                if (File.Exists(jsonPath))
                {
                    var jsonContent = File.ReadAllText(jsonPath);
                    var jsonData = JObject.Parse(jsonContent);
                    var currentPdfPath = jsonData["pdfFile"]?.ToString();

                    // Remove the PDF file if it exists
                    if (!string.IsNullOrEmpty(currentPdfPath))
                    {
                        var pdfFileToDelete = @"c:/pgad" + currentPdfPath;
                        if (File.Exists(pdfFileToDelete))
                        {
                            File.Delete(pdfFileToDelete);
                            Console.WriteLine("Deleted PDF file: " + pdfFileToDelete);
                        }
                    }

                    // Clear the pdfFile property in JSON
                    jsonData["pdfFile"] = "";
                    File.WriteAllText(jsonPath, jsonData.ToString(Newtonsoft.Json.Formatting.Indented));
                    Console.WriteLine("Removed PDF reference for " + filename);

                    var response = new HttpResponseMessage();
                    response.Content = new StringContent("{\"success\":true}");
                    response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                    return Task.FromResult(response);
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("PDF removal error: " + ex.Message);
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
    }

    private Task<HttpResponseMessage> UploadPdf(HttpRequestMessage request)
    {
        if (!IsAuthorized(request))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        }

        try
        {
            var provider = new System.Net.Http.MultipartMemoryStreamProvider();
            request.Content.ReadAsMultipartAsync(provider).Wait();

            string filename = "";
            string pdfFilename = "";
            byte[] fileData = null;

            foreach (var content in provider.Contents)
            {
                var name = content.Headers.ContentDisposition.Name.Trim('\"');
                if (name == "filename")
                {
                    filename = content.ReadAsStringAsync().Result;
                }
                else if (name == "pdfFile")
                {
                    pdfFilename = content.Headers.ContentDisposition.FileName.Trim('\"');
                    fileData = content.ReadAsByteArrayAsync().Result;
                }
            }

            if (!string.IsNullOrEmpty(filename) && fileData != null)
            {
                // Save PDF file
                Directory.CreateDirectory(@"c:/pgad/liturgie/pdf");
                File.WriteAllBytes(@"c:/pgad/liturgie/pdf/" + pdfFilename, fileData);

                // Update JSON file to reference the PDF
                var jsonFilename = filename.Replace(".html", ".json");
                var jsonPath = @"c:/pgad/liturgie/json/" + jsonFilename;

                if (File.Exists(jsonPath))
                {
                    var jsonContent = File.ReadAllText(jsonPath);
                    var jsonData = JObject.Parse(jsonContent);

                    jsonData["pdfFile"] = "/liturgie/pdf/" + pdfFilename;

                    File.WriteAllText(jsonPath, jsonData.ToString(Newtonsoft.Json.Formatting.Indented));
                }

                Console.WriteLine("Uploaded PDF: " + pdfFilename + " for " + filename);

                var response = new HttpResponseMessage();
                response.Content = new StringContent("{\"success\":true,\"pdfFilename\":\"" + pdfFilename + "\"}");
                response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                return Task.FromResult(response);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("PDF upload error: " + ex.Message);
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
    }

    private Task<HttpResponseMessage> UpdateYoutubeInsluit(HttpRequestMessage request)
    {
        if (!IsAuthorized(request))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        }

        try
        {
            var json = request.Content.ReadAsStringAsync().Result;
            var jsonObj = JObject.Parse(json);

            var filename = jsonObj["filename"]?.ToString();
            var youtubeInsluit = jsonObj["youtubeInsluit"]?.ToString();

            if (!string.IsNullOrEmpty(filename))
            {
                // Extract base filename without .html extension
                var jsonFilename = filename.Replace(".html", ".json");
                var jsonPath = @"c:/pgad/liturgie/json/" + jsonFilename;

                if (File.Exists(jsonPath))
                {
                    var jsonContent = File.ReadAllText(jsonPath);
                    var jsonData = JObject.Parse(jsonContent);

                    jsonData["youtubeInsluit"] = youtubeInsluit;

                    File.WriteAllText(jsonPath, jsonData.ToString(Newtonsoft.Json.Formatting.Indented));
                    Console.WriteLine("Updated YouTube Insluit in: " + jsonFilename);

                    var response = new HttpResponseMessage();
                    response.Content = new StringContent("{\"success\":true}");
                    response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                    return Task.FromResult(response);
                }
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("Insluit update error: " + ex.Message);
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
    }

    private static readonly object kerkOnlineLock = new object();
    private static readonly List<KerkOnlineSubscriber> kerkOnlineClients = new List<KerkOnlineSubscriber>();

    // One SSE connection: messages are written in order by a single async pump, so a slow client only delays itself
    private sealed class KerkOnlineSubscriber
    {
        private const int MaxQueued = 100;
        private const int WriteTimeoutMs = 10000;
        private readonly Stream stream;
        private readonly Queue<byte[]> queue = new Queue<byte[]>();
        private bool pumping;
        private bool closed;

        public KerkOnlineSubscriber(Stream stream)
        {
            this.stream = stream;
        }

        // Never blocks; returns false when the client is closed or too slow (it reconnects and receives the full text again)
        public bool Enqueue(byte[] bytes)
        {
            lock (queue)
            {
                if (closed) return false;
                if (queue.Count >= MaxQueued)
                {
                    CloseLocked();
                    return false;
                }

                queue.Enqueue(bytes);
                if (pumping) return true;
                pumping = true;
            }
            Task.Run(Pump);
            return true;
        }

        private async Task Pump()
        {
            while (true)
            {
                byte[] next;
                lock (queue)
                {
                    if (closed || queue.Count == 0)
                    {
                        pumping = false;
                        return;
                    }
                    next = queue.Dequeue();
                }

                try
                {
                    await WriteWithTimeout(next);
                }
                catch
                {
                    lock (queue) { CloseLocked(); }
                    return;
                }
            }
        }

        private async Task WriteWithTimeout(byte[] data)
        {
            var write = WriteAndFlush(data);
            using (var cancelDelay = new CancellationTokenSource())
            {
                if (await Task.WhenAny(write, Task.Delay(WriteTimeoutMs, cancelDelay.Token)) != write)
                {
                    write.ContinueWith(t => { var ignored = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted);
                    throw new TimeoutException();
                }
                cancelDelay.Cancel();
            }
            await write;
        }

        private async Task WriteAndFlush(byte[] data)
        {
            await stream.WriteAsync(data, 0, data.Length);
            await stream.FlushAsync();
        }

        private void CloseLocked()
        {
            closed = true;
            queue.Clear();
            try { stream.Close(); } catch { }
        }
    }

    // Heartbeat detects closed connections and keeps idle streams alive
    private static readonly Timer kerkOnlineHeartbeat = new Timer(_ => BroadcastKerkOnline(": ping\n\n"), null, 15000, 15000);

    private static string KerkOnlineEvent(string name, string text)
    {
        return "event: " + name + "\ndata: " + Newtonsoft.Json.JsonConvert.SerializeObject(text) + "\n\n";
    }

    private static void BroadcastKerkOnline(string message)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(message);
        lock (kerkOnlineLock)
        {
            kerkOnlineClients.RemoveAll(client => !client.Enqueue(bytes));
        }
    }

    // Server-Sent Events: sends the full text on connect, then every appended line as it arrives
    private Task<HttpResponseMessage> StreamKerkOnline(HttpRequestMessage request)
    {
        var response = new HttpResponseMessage(HttpStatusCode.OK);
        response.Content = new PushStreamContent((stream, content, context) =>
        {
            lock (kerkOnlineLock)
            {
                try
                {
                    var path = @"c:/pgad/liturgie/kerk-online.txt";
                    var current = File.Exists(path) ? File.ReadAllText(path) : "";
                    var bytes = System.Text.Encoding.UTF8.GetBytes(KerkOnlineEvent("full", current));
                    // Queued under the same lock as the registration, so no append can arrive before the full text
                    var client = new KerkOnlineSubscriber(stream);
                    client.Enqueue(bytes);
                    kerkOnlineClients.Add(client);
                }
                catch
                {
                    try { stream.Close(); } catch { }
                }
            }
        }, new MediaTypeHeaderValue("text/event-stream"));
        response.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
        response.Headers.Add("X-Accel-Buffering", "no");
        return Task.FromResult(response);
    }

    // Appends the posted text (plain body or JSON {"text":"..."}) as a new line to the kerk-online textfile
    private static readonly HttpClient translateClient = new HttpClient();
    private static readonly string deeplKey = ServerConfig.Get("deepl_api_key");
    // Free keys end in ":fx" and must use the api-free host
    private static readonly string deeplUrl = (deeplKey != null && deeplKey.EndsWith(":fx") ? "https://api-free.deepl.com" : "https://api.deepl.com") + "/v2/translate";
    private static readonly Dictionary<string, string> deeplTargets = new Dictionary<string, string> { { "en", "EN-GB" }, { "uk", "UK" }, { "de", "DE" }, { "pl", "PL" } };
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> translationCache = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();

    private static long deeplCharsSinceStart;

    // Usage calls do not count against the quota
    private static async Task LogDeeplUsage(int requestChars)
    {
        var total = System.Threading.Interlocked.Add(ref deeplCharsSinceStart, requestChars);
        var message = "DeepL: " + requestChars + " tekens deze vertaling, " + total + " sinds serverstart";
        try
        {
            var usageRequest = new HttpRequestMessage(HttpMethod.Get, deeplUrl.Replace("/translate", "/usage"));
            usageRequest.Headers.TryAddWithoutValidation("Authorization", "DeepL-Auth-Key " + deeplKey);
            var usage = JObject.Parse(await (await translateClient.SendAsync(usageRequest)).Content.ReadAsStringAsync());
            message += ", maand: " + usage["character_count"] + " / " + usage["character_limit"];
        }
        catch { }
        Console.WriteLine(message);
    }

    // Translates all lines that are not cached yet; returns false when DeepL fails
    private static async Task<bool> TranslateMissing(string target, List<string> lines)
    {
        var missing = lines.Where(l => !string.IsNullOrWhiteSpace(l) && !translationCache.ContainsKey(target + "|" + l)).Distinct().ToList();
        var requestChars = 0;
        for (int offset = 0; offset < missing.Count; offset += 50)
        {
            // DeepL accepts at most 50 texts per request
            var batch = missing.Skip(offset).Take(50).ToList();
            var payload = new JObject { { "text", new JArray(batch) }, { "source_lang", "NL" }, { "target_lang", deeplTargets[target] } };

            var deeplRequest = new HttpRequestMessage(HttpMethod.Post, deeplUrl);
            deeplRequest.Headers.TryAddWithoutValidation("Authorization", "DeepL-Auth-Key " + deeplKey);
            deeplRequest.Content = new StringContent(payload.ToString(), System.Text.Encoding.UTF8, "application/json");

            var reply = await translateClient.SendAsync(deeplRequest);
            if (!reply.IsSuccessStatusCode)
            {
                Console.WriteLine("DeepL error: " + (int)reply.StatusCode);
                return false;
            }

            var translated = JObject.Parse(await reply.Content.ReadAsStringAsync())["translations"] as JArray;
            if (translated == null || translated.Count != batch.Count)
            {
                return false;
            }

            if (translationCache.Count > 5000) translationCache.Clear();
            for (int i = 0; i < batch.Count; i++)
            {
                translationCache[target + "|" + batch[i]] = translated[i]["text"].ToString();
            }
            requestChars += batch.Sum(l => l.Length);
        }

        if (requestChars > 0) await LogDeeplUsage(requestChars);
        return true;
    }

    // Public endpoint for visitors: translates Dutch lines via DeepL; limits and cache protect the monthly quota
    private async Task<HttpResponseMessage> TranslateKerkOnline(HttpRequestMessage request)
    {
        try
        {
            if (string.IsNullOrEmpty(deeplKey))
            {
                Console.WriteLine("Translate error: deepl_api_key is not set in " + ServerConfig.Path);
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            var body = JObject.Parse(await request.Content.ReadAsStringAsync());
            var target = body["target"]?.ToString();
            var lines = (body["lines"] as JArray)?.Select(t => t.ToString()).ToList();

            if (target == null || !deeplTargets.ContainsKey(target) || lines == null || lines.Count == 0 || lines.Count > 200 || lines.Any(l => l.Length > 1000))
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }

            if (!await TranslateMissing(target, lines))
            {
                return new HttpResponseMessage(HttpStatusCode.BadGateway);
            }

            var result = new JArray(lines.Select(l =>
            {
                string t;
                return string.IsNullOrWhiteSpace(l) ? l : (translationCache.TryGetValue(target + "|" + l, out t) ? t : l);
            }));
            var response = new HttpResponseMessage();
            response.Content = new StringContent(new JObject { { "lines", result } }.ToString(), System.Text.Encoding.UTF8, "application/json");
            return response;
        }
        catch (Exception ex)
        {
            Console.WriteLine("Translate error: " + ex.Message);
            return new HttpResponseMessage(HttpStatusCode.BadGateway);
        }
    }

    // Empties the kerk-online text and translations, and tells connected pages to empty their box
    public static void ClearKerkOnline()
    {
        lock (kerkOnlineLock)
        {
            var path = @"c:/pgad/liturgie/kerk-online.txt";
            if (File.Exists(path)) File.WriteAllText(path, "");
            translationCache.Clear();
            ttsCache.Clear();
            BroadcastKerkOnline(KerkOnlineEvent("full", ""));
        }
    }

    private static readonly string azureSpeechKey = ServerConfig.Get("azure_speech_key");
    private static readonly string azureSpeechRegion = ServerConfig.Get("azure_speech_region");
    private static readonly Dictionary<string, string> ttsVoices = new Dictionary<string, string>
    {
        { "nl", "nl-NL-FennaNeural" }, { "en", "en-GB-SoniaNeural" }, { "uk", "uk-UA-PolinaNeural" }, { "de", "de-DE-KatjaNeural" }, { "pl", "pl-PL-ZofiaNeural" }
    };
    // Shared tasks: listeners asking for the same line at the same moment cause one translation and one Azure call
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task<byte[]>> ttsCache = new System.Collections.Concurrent.ConcurrentDictionary<string, Task<byte[]>>();

    private static async Task<byte[]> SynthesizeLine(string lang, string line)
    {
        var text = line;
        if (lang != "nl")
        {
            string translated;
            if (!await TranslateMissing(lang, new List<string> { line }) || !translationCache.TryGetValue(lang + "|" + line, out translated))
            {
                throw new Exception("translation failed");
            }
            text = translated;
        }

        var voice = ttsVoices[lang];
        var ssml = "<speak version='1.0' xml:lang='" + voice.Substring(0, 5) + "'><voice name='" + voice + "'>" + System.Security.SecurityElement.Escape(text) + "</voice></speak>";
        var azureRequest = new HttpRequestMessage(HttpMethod.Post, "https://" + azureSpeechRegion + ".tts.speech.microsoft.com/cognitiveservices/v1");
        azureRequest.Headers.TryAddWithoutValidation("Ocp-Apim-Subscription-Key", azureSpeechKey);
        azureRequest.Headers.TryAddWithoutValidation("X-Microsoft-OutputFormat", "audio-24khz-48kbitrate-mono-mp3");
        azureRequest.Headers.TryAddWithoutValidation("User-Agent", "pgad-kerkonline");
        azureRequest.Content = new StringContent(ssml, System.Text.Encoding.UTF8, "application/ssml+xml");

        var reply = await translateClient.SendAsync(azureRequest);
        if (!reply.IsSuccessStatusCode)
        {
            throw new Exception("Azure TTS error " + (int)reply.StatusCode);
        }
        Console.WriteLine("Azure TTS: " + text.Length + " tekens (" + lang + ")");
        return await reply.Content.ReadAsByteArrayAsync();
    }

    // Public endpoint: spoken audio (mp3) of one line of the current service in the requested language
    private async Task<HttpResponseMessage> TtsKerkOnline(HttpRequestMessage request)
    {
        try
        {
            if (string.IsNullOrEmpty(azureSpeechKey) || string.IsNullOrEmpty(azureSpeechRegion))
            {
                Console.WriteLine("TTS error: azure_speech_key or azure_speech_region is not set in " + ServerConfig.Path);
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
            var lang = query["lang"];
            var line = query["line"];
            if (lang == null || !ttsVoices.ContainsKey(lang) || string.IsNullOrWhiteSpace(line) || line.Length > 1000)
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest);
            }

            // Only lines of the current service are synthesized, so arbitrary text cannot use up the quota
            string current;
            lock (kerkOnlineLock)
            {
                current = File.Exists(@"c:/pgad/liturgie/kerk-online.txt") ? File.ReadAllText(@"c:/pgad/liturgie/kerk-online.txt") : "";
            }
            if (!System.Text.RegularExpressions.Regex.Split(current, "\r?\n").Contains(line))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            var key = lang + "|" + line;
            if (ttsCache.Count > 500) ttsCache.Clear();
            byte[] audio;
            try
            {
                audio = await ttsCache.GetOrAdd(key, k => SynthesizeLine(lang, line));
            }
            catch
            {
                Task<byte[]> failed;
                ttsCache.TryRemove(key, out failed);
                throw;
            }

            HttpResponseMessage response;
            var range = request.Headers.Range != null ? request.Headers.Range.Ranges.FirstOrDefault() : null;
            if (range != null)
            {
                // Safari and Android request media in byte ranges
                long total = audio.Length;
                long from = range.From.HasValue ? range.From.Value : Math.Max(0, total - (range.To ?? 0));
                long to = range.From.HasValue && range.To.HasValue ? Math.Min(range.To.Value, total - 1) : total - 1;
                if (from > to)
                {
                    return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable);
                }

                response = new HttpResponseMessage(HttpStatusCode.PartialContent);
                response.Content = new ByteArrayContent(audio, (int)from, (int)(to - from + 1));
                response.Content.Headers.ContentType = new MediaTypeHeaderValue("audio/mpeg");
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, total);
            }
            else
            {
                response = new HttpResponseMessage(HttpStatusCode.OK);
                response.Content = new ByteArrayContent(audio);
                response.Content.Headers.ContentType = new MediaTypeHeaderValue("audio/mpeg");
            }
            response.Headers.AcceptRanges.Add("bytes");
            response.Headers.CacheControl = new CacheControlHeaderValue { Public = true, MaxAge = TimeSpan.FromHours(1) };
            return response;
        }
        catch (Exception ex)
        {
            Console.WriteLine("TTS error: " + ex.Message);
            return new HttpResponseMessage(HttpStatusCode.BadGateway);
        }
    }

    private Task<HttpResponseMessage> ClearKerkOnlineRequest(HttpRequestMessage request)
    {
        if (!IsAuthorized(request))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        }

        try
        {
            ClearKerkOnline();
            var response = new HttpResponseMessage();
            response.Content = new StringContent("{\"success\":true}");
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return Task.FromResult(response);
        }
        catch (Exception ex)
        {
            Console.WriteLine("Kerk online clear error: " + ex.Message);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.InternalServerError));
        }
    }

    private Task<HttpResponseMessage> AppendKerkOnline(HttpRequestMessage request)
    {
        if (!IsAuthorized(request))
        {
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        }

        try
        {
            var text = request.Content.ReadAsStringAsync().Result;
            var mediaType = request.Content.Headers.ContentType != null ? request.Content.Headers.ContentType.MediaType : null;
            if (mediaType == "application/json")
            {
                text = JObject.Parse(text)["text"]?.ToString();
            }

            if (!string.IsNullOrEmpty(text))
            {
                var path = @"c:/pgad/liturgie/kerk-online.txt";
                lock (kerkOnlineLock)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.AppendAllText(path, text + Environment.NewLine);
                    BroadcastKerkOnline(KerkOnlineEvent("append", text + Environment.NewLine));
                }

                var response = new HttpResponseMessage();
                response.Content = new StringContent("{\"success\":true}");
                response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                return Task.FromResult(response);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine("Kerk online append error: " + ex.Message);
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadRequest));
    }

    // Kerk-online requests (text, translation, speech) never wait; all other requests share a limited number of slots
    private const int OtherRequestSlots = 8;
    private static readonly SemaphoreSlim otherRequestSlots = new SemaphoreSlim(OtherRequestSlots, OtherRequestSlots);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.RequestUri.LocalPath.StartsWith("/api/kerkonline/", StringComparison.OrdinalIgnoreCase))
        {
            return await HandleRequest(request);
        }

        await otherRequestSlots.WaitAsync(cancellationToken);
        try
        {
            return await HandleRequest(request);
        }
        finally
        {
            otherRequestSlots.Release();
        }
    }

    private async Task<HttpResponseMessage> HandleRequest(HttpRequestMessage request)
    {
        Console.Write(System.DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " =>");
        Console.Write("Request:" + request.RequestUri.LocalPath);
        var response = ProcessRequest(request);

        Console.WriteLine(response != null ? " [OK]" : " [NOK]");

        if (response != null)
        {
            return await response;
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private Task<HttpResponseMessage> HandleSitemap(HttpRequestMessage request)
    {
        try
        {
            var sitemapXml = GenerateSitemapXml();
            var response = new HttpResponseMessage();
            response.Content = new StringContent(sitemapXml, System.Text.Encoding.UTF8, "application/xml");
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
            return Task.FromResult(response);
        }
        catch (Exception ex)
        {
            Console.WriteLine("Sitemap generation error: " + ex.Message);
            // Return a basic valid sitemap on error
            var fallbackSitemap = @"<?xml version=""1.0"" encoding=""UTF-8""?>
<urlset xmlns=""http://www.sitemaps.org/schemas/sitemap/0.9"">
  <url>
    <loc>https://pgad.dsea.nl/</loc>
    <lastmod>" + DateTime.Now.ToString("yyyy-MM-dd") + @"</lastmod>
    <changefreq>weekly</changefreq>
    <priority>1.0</priority>
  </url>
</urlset>";
            var response = new HttpResponseMessage();
            response.Content = new StringContent(fallbackSitemap, System.Text.Encoding.UTF8, "application/xml");
            response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
            return Task.FromResult(response);
        }
    }

    private string GenerateSitemapXml()
    {
        var sitemapBuilder = new System.Text.StringBuilder();
        sitemapBuilder.AppendLine("<?xml version=\"1.0\" encoding=\"UTF-8\"?>");
        sitemapBuilder.AppendLine("<urlset xmlns=\"http://www.sitemaps.org/schemas/sitemap/0.9\">");

        // Add homepage
        sitemapBuilder.AppendLine("  <url>");
        sitemapBuilder.AppendLine("    <loc>https://pgad.dsea.nl/</loc>");
        sitemapBuilder.AppendLine("    <lastmod>" + DateTime.Now.ToString("yyyy-MM-dd") + "</lastmod>");
        sitemapBuilder.AppendLine("    <changefreq>weekly</changefreq>");
        sitemapBuilder.AppendLine("    <priority>1.0</priority>");
        sitemapBuilder.AppendLine("  </url>");

        // Add all HTML pages from html/ directory
        var htmlDir = @"c:/pgad/html";
        if (Directory.Exists(htmlDir))
        {
            var htmlFiles = Directory.GetFiles(htmlDir, "*.html");
            foreach (var htmlFile in htmlFiles.OrderBy(f => f))
            {
                var fileName = Path.GetFileName(htmlFile);

                // Skip Google verification files and other non-content files
                if (fileName.StartsWith("google") || fileName.Contains("verification"))
                    continue;

                // Validate filename (should not contain special characters that break XML)
                if (string.IsNullOrWhiteSpace(fileName) || fileName.Contains("<") || fileName.Contains(">"))
                    continue;

                var lastModified = File.GetLastWriteTime(htmlFile).ToString("yyyy-MM-dd");
                var priority = GetPagePriority(fileName);
                var changeFreq = GetChangeFrequency(fileName);

                sitemapBuilder.AppendLine("  <url>");
                sitemapBuilder.AppendLine("    <loc>https://pgad.dsea.nl/html/" + fileName + "</loc>");
                sitemapBuilder.AppendLine("    <lastmod>" + lastModified + "</lastmod>");
                sitemapBuilder.AppendLine("    <changefreq>" + changeFreq + "</changefreq>");
                sitemapBuilder.AppendLine("    <priority>" + priority.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "</priority>");
                sitemapBuilder.AppendLine("  </url>");
            }
        }

        sitemapBuilder.AppendLine("</urlset>");
        return sitemapBuilder.ToString();
    }

    private double GetPagePriority(string fileName)
    {
        // Define priorities based on page importance
        var highPriorityPages = new[] { "contact.html", "missie-visie.html" };
        var mediumPriorityPages = new[] { "kerkenraad.html", "moderamen.html", "pastoraalteam.html", "diaconaat.html", "cantorij.html", "over-vieren.html", "zending.html", "voorgangers.html" };
        var lowPriorityPages = new[] { "cvk-bergroting-en-jaarrekeningen.html", "decleratie-formulier.html", "kerkbalans.html", "tarieven-en-betalingen.html", "verhuur-aanhanger.html", "hans-de-booij.html" };

        if (highPriorityPages.Contains(fileName)) return 0.9;
        if (mediumPriorityPages.Contains(fileName)) return 0.8;
        if (lowPriorityPages.Contains(fileName)) return 0.5;

        return 0.7; // Default priority
    }

    private string GetChangeFrequency(string fileName)
    {
        // Define change frequencies based on content type
        var yearlyPages = new[] { "cvk-bergroting-en-jaarrekeningen.html", "decleratie-formulier.html", "kerkbalans.html", "tarieven-en-betalingen.html", "verhuur-aanhanger.html", "gebouw-galluskerk.html", "gebouw-martinikerk.html", "perspective.html", "beleidsplan-cvk.html", "college-van-kerkrentmeesters.html" };

        if (yearlyPages.Contains(fileName)) return "yearly";
        return "monthly"; // Default to monthly for most pages
    }

    private Task<HttpResponseMessage> HandleRootIndex(HttpRequestMessage request)
    {
        string countersFile = "counters.txt";
        if (System.IO.File.Exists(countersFile))
        {
            string s = System.IO.File.ReadAllText(countersFile);
            vistitors = int.Parse(s) + 1;
            Console.WriteLine($"{vistitors} visitors");
            Console.Beep(2000, 100);
        }

        System.IO.File.WriteAllText(countersFile, vistitors.ToString());

        return GetFile("/index.html", "text/html");
    }

    private Task<HttpResponseMessage> HandleLogout(HttpRequestMessage request)
    {
        IEnumerable<string> authHeaders;
        if (request.Headers.TryGetValues("X-Auth-Token", out authHeaders))
        {
            var token = authHeaders.FirstOrDefault();
            validTokens.Remove(token);
        }
        var response = new HttpResponseMessage();
        response.Content = new StringContent("{\"success\":true}");
        response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        return Task.FromResult(response);
    }

    private Task<HttpResponseMessage> HandleAuthorization(HttpRequestMessage request)
    {
        try
        {
            var json = request.Content.ReadAsStringAsync().Result;
            // Simple JSON parsing for username and password
            var userMatch = System.Text.RegularExpressions.Regex.Match(json, "\"username\"\\s*:\\s*\"([^\"]+)\"");
            var passMatch = System.Text.RegularExpressions.Regex.Match(json, "\"password\"\\s*:\\s*\"([^\"]+)\"");

            var username = userMatch.Success ? userMatch.Groups[1].Value : "";
            var password = passMatch.Success ? passMatch.Groups[1].Value : "";

            if (username == ADMIN_USERNAME && password == ADMIN_PASSWORD)
            {
                var token = Guid.NewGuid().ToString();
                validTokens.Add(token);
                var response = new HttpResponseMessage();
                response.Content = new StringContent("{\"success\":true,\"token\":\"" + token + "\"}");
                response.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
                Console.WriteLine("Login successful for: " + username);
                return Task.FromResult(response);
            }
            Console.WriteLine("Login failed - invalid credentials");
        }
        catch (Exception ex)
        {
            Console.WriteLine("Login error: " + ex.Message);
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
    }

    private Task<HttpResponseMessage> ProcessRequest(HttpRequestMessage request)
    {
        try
        {
            string line = request.RequestUri.LocalPath;

            string path = Path.GetDirectoryName(line);

            // Handle authorization endpoints
            if (line == "/api/auth/login")
            {
                return HandleAuthorization(request);
            }

            if (line == "/api/auth/logout")
            {
                return HandleLogout(request);
            }

            // Update YouTube insluit code in liturgie JSON file
            if (line == "/api/liturgie/update-insluit" && request.Method == HttpMethod.Post)
            {
                return UpdateYoutubeInsluit(request);
            }

            // Upload PDF for liturgie
            if (line == "/api/liturgie/upload-pdf" && request.Method == HttpMethod.Post)
            {
                return UploadPdf(request);
            }

            if (line == "/api/liturgie/remove-pdf" && request.Method == HttpMethod.Post)
            {
                return RemovePdf(request);

            }

            if (line == "/api/kerkonline/stream" && request.Method == HttpMethod.Get)
            {
                return StreamKerkOnline(request);
            }

            if (line == "/api/kerkonline/translate" && request.Method == HttpMethod.Post)
            {
                return TranslateKerkOnline(request);
            }

            if (line == "/api/kerkonline/tts" && request.Method == HttpMethod.Get)
            {
                return TtsKerkOnline(request);
            }

            if (line == "/api/kerkonline/append" && request.Method == HttpMethod.Post)
            {
                return AppendKerkOnline(request);
            }

            if (line == "/api/kerkonline/clear" && request.Method == HttpMethod.Post)
            {
                return ClearKerkOnlineRequest(request);
            }

            // For authorized requests, add to console output
            if (IsAuthorized(request))
            {
                Console.ForegroundColor = ConsoleColor.Green;
                Console.Write(" [AUTHORIZED]");
                Console.ResetColor();
            }

            if (line == "/")
            {
                return HandleRootIndex(request);
            }

            // Handle sitemap.xml request (with or without trailing slash)
            if (line == "/sitemap.xml" || line == "/sitemap.xml/")
            {
                return HandleSitemap(request);
            }

            // Handle robots.txt request (with or without trailing slash)
            if (line == "/robots.txt" || line == "/robots.txt/")
            {
                return GetFile("/robots.txt", "text/plain");
            }

            // Let ACME challenge files be served from /.well-known/acme-challenge/
            if (line.StartsWith("/.well-known/acme-challenge/"))
            {
                return GetFile(line, "text/plain");
            }

            // Allow serving HTML verification files from root (Google Search Console, Bing, etc.)
            if (Path.GetExtension(line) == ".html" && !line.StartsWith("/html/"))
            {
                // Check if file exists in root for verification files
                string filePath = @"c:/pgad" + line;
                if (System.IO.File.Exists(filePath))
                {
                    return GetFile(line, "text/html");
                }
            }

            // All .html requests: serve the fragment only when explicitly asked; otherwise serve shell
            if (Path.GetExtension(line) == ".html")
            {
                bool isFragmentRequest = request.Headers.Contains("X-Fragment-Request");

                if (isFragmentRequest)
                {
                    return GetFile(line, "text/html");
                }

                // Serve shell (index.html) so client-side loader can inject fragment
                return GetFile("/index.html", "text/html");
            }

            if (line.StartsWith("/images/") || line.StartsWith("/assets/") || line.StartsWith("/pdf/") || line.StartsWith("/html/") || line.StartsWith("/json/") || line.StartsWith("/liturgie/"))
            {
                string ext = Path.GetExtension(line);

                switch (ext)
                {
                    case ".css": return GetFile(line, "text/css");
                    case ".js": return GetFile(line, "text/jscript");
                    case ".txt": return GetFile(line, "text/plain");
                    case ".xml": return GetFile(line, "application/xml");
                    case ".ico": return GetFile(line, "image/x-icon");
                    case ".jpg": return GetFile(line, "image/jpeg");
                    case ".png": return GetFile(line, "image/png");
                    case ".woff2": return GetFile(line, "font/woff2");
                    case ".pdf": return GetFile(line, "application/pdf");
                    case ".json": return GetFile(line, "application/json");
                }
            }

        }
        catch (Exception e)
        {
            Console.WriteLine($"FAILURE {e.Message} \r\n {e.StackTrace}");
            Console.Beep(500, 1000);
        }

        return null;
    }
}

