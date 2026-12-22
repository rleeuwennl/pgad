using System;
using System.Collections;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using NAudio.Wave;

namespace KerkOnlineClient
{
    // Usage: KerkOnlineClient [baseUrl] [username] [microfoon-index] [--config C:\kerkonlineclient.json] [--deepgram-key API_KEY] [--partials true|false]
    // Dutch speech from the default microphone (Deepgram streaming) and every typed line is sent to /api/kerkonline/append.
    // Empty line ends the program.
    public class Program
    {
        private const string DefaultBaseUrl = "https://pgad.dsea.nl";
        private const string DefaultConfigPath = @"C:\kerkonlineclient.json";
        private const int AudioBufferMs = 100;
        private const bool DefaultSendPartialsToServer = false;
        private const int DeepgramPartialMinIntervalMs = 200;
        private const string DeepgramModel = "nova-2";

        private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
        private static HttpClient http;
        private static AppConfig config;
        private static string username;
        private static string password;
        private static string token;

        static int Main(string[] args)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;

            if (args.Any(arg => string.Equals(arg, "--mic-test", StringComparison.OrdinalIgnoreCase)))
            {
                return RunMicrophoneTest(args);
            }

            string configPath = GetOptionValue(args, "--config");
            if (string.IsNullOrWhiteSpace(configPath))
            {
                configPath = DefaultConfigPath;
            }

            config = LoadConfig(configPath);
            if (config == null)
            {
                return 1;
            }

            string[] positional = GetPositionalArguments(args);
            string baseUrl = ((positional.Length > 0 ? positional[0] : config.BaseUrl) ?? DefaultBaseUrl).TrimEnd('/');
            http = new HttpClient { BaseAddress = new Uri(baseUrl) };

            username = positional.Length > 1 ? positional[1] : config.Username;
            password = config.Password;

            if (string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(password) || IsPlaceholderValue(password))
            {
                Console.WriteLine("Configuratie onvolledig: username/password ontbreekt in " + configPath + ".");
                return 1;
            }

            try
            {
                return Run(args).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Console.WriteLine("Fout: " + ex.Message);
                return 1;
            }
        }

        private static int RunMicrophoneTest(string[] args)
        {
            if (WaveIn.DeviceCount == 0)
            {
                Console.WriteLine("Geen microfoon gevonden.");
                return 1;
            }

            int microphoneIndex = 0;
            int durationSeconds = 5;
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "--mic-test")
                {
                    int.TryParse(args[i + 1], out durationSeconds);
                    if (i + 2 < args.Length)
                    {
                        int.TryParse(args[i + 2], out microphoneIndex);
                    }
                }
            }

            if (microphoneIndex < 0 || microphoneIndex >= WaveIn.DeviceCount)
            {
                Console.WriteLine("Ongeldige microfoon-index: " + microphoneIndex);
                return 1;
            }

            Console.WriteLine("Beschikbare microfoons:");
            for (int i = 0; i < WaveIn.DeviceCount; i++)
            {
                Console.WriteLine("  " + i + ": " + WaveIn.GetCapabilities(i).ProductName);
            }

            double peak = 0;
            double sumSquares = 0;
            long sampleCount = 0;
            using (var mic = new WaveInEvent
            {
                DeviceNumber = microphoneIndex,
                WaveFormat = new WaveFormat(16000, 16, 1),
                BufferMilliseconds = 100
            })
            {
                mic.DataAvailable += (sender, e) =>
                {
                    for (int i = 0; i < e.BytesRecorded; i += 2)
                    {
                        float sample = BitConverter.ToInt16(e.Buffer, i) / 32768f;
                        sumSquares += sample * sample;
                        peak = Math.Max(peak, Math.Abs(sample));
                        sampleCount++;
                    }
                };
                mic.RecordingStopped += (sender, e) =>
                {
                    if (e.Exception != null)
                    {
                        Console.WriteLine("Opnamefout: " + e.Exception.Message);
                    }
                };

                try
                {
                    mic.StartRecording();
                }
                catch (Exception ex)
                {
                    Console.WriteLine("Microfoon kon niet worden geopend: " + ex.Message);
                    return 1;
                }

                Console.WriteLine("Test microfoon " + microphoneIndex + " gedurende " + durationSeconds + " seconden...");
                System.Threading.Thread.Sleep(durationSeconds * 1000);
                mic.StopRecording();
            }

            if (sampleCount == 0)
            {
                Console.WriteLine("Geen audiobuffers ontvangen.");
                return 1;
            }

            double rms = Math.Sqrt(sumSquares / sampleCount);
            Console.WriteLine("Audiobuffers ontvangen: " + sampleCount + " samples.");
            Console.WriteLine("RMS: " + rms.ToString("0.000") + ", piek: " + peak.ToString("0.000") + ".");
            return peak < 0.001 ? 1 : 0;
        }

        private static async Task<int> Run(string[] args)
        {
            Console.WriteLine("STT engine: deepgram.");

            if (!await Login())
            {
                Console.WriteLine("Inloggen mislukt.");
                return 1;
            }

            Console.WriteLine("Verbonden met " + http.BaseAddress + ".");

            if (!await Clear())
            {
                Console.WriteLine("Waarschuwing: tekst op de server kon niet worden gewist.");
            }

            // Single sender keeps the order of the lines and keeps the other threads fast
            var texts = new BlockingCollection<string>();
            var sender = Task.Run(() =>
            {
                foreach (var text in texts.GetConsumingEnumerable())
                {
                    Console.WriteLine(Append(text).GetAwaiter().GetResult() ? "  verzonden: " + text : "  MISLUKT: " + text);
                }
            });
            string[] positional = GetPositionalArguments(args);
            int microphoneIndex = config.MicrophoneIndex;
            if (positional.Length > 2 && !int.TryParse(positional[2], out microphoneIndex))
            {
                Console.WriteLine("Ongeldige microfoon-index: " + positional[2]);
                return 1;
            }

            if (WaveIn.DeviceCount == 0)
            {
                Console.WriteLine("Geen microfoon gevonden. Controleer de Windows Privacy-instellingen voor microfoon en sluit eventuele exclusieve audioapplicaties.");
                return 1;
            }

            Console.WriteLine("Beschikbare microfoons:");
            for (int i = 0; i < WaveIn.DeviceCount; i++)
            {
                var capabilities = WaveIn.GetCapabilities(i);
                Console.WriteLine("  " + i + ": " + capabilities.ProductName);
            }
            if (microphoneIndex < 0 || microphoneIndex >= WaveIn.DeviceCount)
            {
                Console.WriteLine("Microfoon-index " + microphoneIndex + " bestaat niet.");
                return 1;
            }

            var selectedMicrophone = WaveIn.GetCapabilities(microphoneIndex);
            Console.WriteLine("Microfoon geselecteerd: " + microphoneIndex + ": " + selectedMicrophone.ProductName);
            bool sendPartialsToServer = ParseBooleanOption(
                GetOptionValue(args, "--partials"),
                config.SendPartialsToServer.HasValue ? config.SendPartialsToServer.Value : DefaultSendPartialsToServer);
            string deepgramApiKey = GetOptionValue(args, "--deepgram-key");
            if (string.IsNullOrWhiteSpace(deepgramApiKey))
            {
                deepgramApiKey = Environment.GetEnvironmentVariable("DEEPGRAM_API_KEY");
            }
            if (string.IsNullOrWhiteSpace(deepgramApiKey))
            {
                deepgramApiKey = config.DeepgramApiKey;
            }
            if (string.IsNullOrWhiteSpace(deepgramApiKey) || IsPlaceholderValue(deepgramApiKey))
            {
                Console.WriteLine("Deepgram API key ontbreekt. Zet --deepgram-key, environment variable DEEPGRAM_API_KEY, of deepgramApiKey in config.");
                return 1;
            }

            string deepgramModel = string.IsNullOrWhiteSpace(config.DeepgramModel) ? DeepgramModel : config.DeepgramModel;
            await RunDeepgramStreaming(texts, microphoneIndex, selectedMicrophone, deepgramApiKey, sendPartialsToServer, deepgramModel);

            texts.CompleteAdding();
            await sender;
            await Logout();
            return 0;
        }

        private static async Task RunDeepgramStreaming(
            BlockingCollection<string> texts,
            int microphoneIndex,
            WaveInCapabilities selectedMicrophone,
            string deepgramApiKey,
            bool sendPartialsToServer,
            string deepgramModel)
        {
            var socketUri = new Uri("wss://api.deepgram.com/v1/listen?encoding=linear16&sample_rate=16000&channels=1&interim_results=true&language=nl&model=" + Uri.EscapeDataString(deepgramModel) + "&endpointing=200");
            using (var socket = new ClientWebSocket())
            {
                socket.Options.SetRequestHeader("Authorization", "Token " + deepgramApiKey);
                await socket.ConnectAsync(socketUri, CancellationToken.None);
                Console.WriteLine("Deepgram streaming verbonden (" + deepgramModel + ").");

                var audioChunks = new BlockingCollection<byte[]>();
                var senderTask = Task.Run(async () =>
                {
                    try
                    {
                        foreach (var chunk in audioChunks.GetConsumingEnumerable())
                        {
                            if (socket.State != WebSocketState.Open) break;
                            await socket.SendAsync(new ArraySegment<byte>(chunk), WebSocketMessageType.Binary, true, CancellationToken.None);
                        }
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("Audio upload fout: " + ex.Message);
                    }
                });

                var receiverTask = Task.Run(async () =>
                {
                    var messageBuffer = new byte[8192];
                    string emittedTranscript = string.Empty;
                    DateTime lastPartialSentAt = DateTime.MinValue;
                    while (socket.State == WebSocketState.Open || socket.State == WebSocketState.CloseSent)
                    {
                        var payload = new StringBuilder();
                        WebSocketReceiveResult result;
                        do
                        {
                            result = await socket.ReceiveAsync(new ArraySegment<byte>(messageBuffer), CancellationToken.None);
                            if (result.MessageType == WebSocketMessageType.Close) return;
                            payload.Append(Encoding.UTF8.GetString(messageBuffer, 0, result.Count));
                        } while (!result.EndOfMessage);

                        bool isFinal;
                        string transcript = ExtractDeepgramTranscript(payload.ToString(), out isFinal);
                        if (string.IsNullOrWhiteSpace(transcript)) continue;

                        string delta = GetAppendDelta(emittedTranscript, transcript);

                        if (isFinal)
                        {
                            if (!string.IsNullOrWhiteSpace(delta))
                            {
                                texts.Add(delta);
                            }
                            emittedTranscript = string.Empty;
                        }
                        else
                        {
                            if (!sendPartialsToServer) continue;
                            if ((DateTime.UtcNow - lastPartialSentAt).TotalMilliseconds < DeepgramPartialMinIntervalMs) continue;
                            if (string.IsNullOrWhiteSpace(delta)) continue;
                            texts.Add(delta);
                            emittedTranscript = transcript;
                            lastPartialSentAt = DateTime.UtcNow;
                        }
                    }
                });

                using (var mic = new WaveInEvent
                {
                    DeviceNumber = microphoneIndex,
                    WaveFormat = new WaveFormat(16000, 16, 1),
                    BufferMilliseconds = AudioBufferMs
                })
                {
                    bool firstAudioBuffer = true;
                    mic.DataAvailable += (s, e) =>
                    {
                        if (firstAudioBuffer)
                        {
                            Console.WriteLine("Microfoon levert audio: opname actief.");
                            firstAudioBuffer = false;
                        }
                        var chunk = new byte[e.BytesRecorded];
                        Buffer.BlockCopy(e.Buffer, 0, chunk, 0, e.BytesRecorded);
                        audioChunks.Add(chunk);
                    };
                    mic.RecordingStopped += (s, e) =>
                    {
                        if (e.Exception != null)
                        {
                            Console.WriteLine("Opname gestopt met fout: " + e.Exception.Message);
                        }
                    };

                    try
                    {
                        mic.StartRecording();
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine("Microfoon kon niet worden geopend: " + ex.Message);
                        return;
                    }

                    Console.WriteLine("Luistert naar " + selectedMicrophone.ProductName + " via Deepgram. Lege regel stopt.");
                    string line;
                    while (!string.IsNullOrEmpty(line = Console.ReadLine()))
                    {
                        texts.Add(line);
                    }
                    mic.StopRecording();
                }

                audioChunks.CompleteAdding();
                await senderTask;
                if (socket.State == WebSocketState.Open)
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "client-stop", CancellationToken.None);
                }
                await receiverTask;
            }
        }

        private static string GetOptionValue(string[] args, string option)
        {
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], option, StringComparison.OrdinalIgnoreCase))
                {
                    return args[i + 1];
                }
            }
            return null;
        }

        private static bool ParseBooleanOption(string value, bool fallback)
        {
            if (string.IsNullOrWhiteSpace(value)) return fallback;
            bool parsed;
            if (bool.TryParse(value, out parsed)) return parsed;
            if (string.Equals(value, "ja", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "yes", StringComparison.OrdinalIgnoreCase) || value == "1") return true;
            if (string.Equals(value, "nee", StringComparison.OrdinalIgnoreCase) || string.Equals(value, "no", StringComparison.OrdinalIgnoreCase) || value == "0") return false;
            return fallback;
        }

        private static bool IsPlaceholderValue(string value)
        {
            return !string.IsNullOrWhiteSpace(value)
                && value.StartsWith("VUL_HIER_", StringComparison.OrdinalIgnoreCase);
        }

        private static AppConfig LoadConfig(string path)
        {
            try
            {
                if (!File.Exists(path))
                {
                    Console.WriteLine("Config bestand niet gevonden: " + path);
                    return null;
                }

                var json = File.ReadAllText(path);
                var loaded = Json.Deserialize<AppConfig>(json);
                if (loaded == null)
                {
                    Console.WriteLine("Config bestand is leeg of ongeldig: " + path);
                    return null;
                }
                return loaded;
            }
            catch (Exception ex)
            {
                Console.WriteLine("Config laden mislukt (" + path + "): " + ex.Message);
                return null;
            }
        }

        private static string[] GetPositionalArguments(string[] args)
        {
            var positional = new List<string>();
            for (int i = 0; i < args.Length; i++)
            {
                var current = args[i];
                if (current.StartsWith("--", StringComparison.Ordinal))
                {
                    if (i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                    {
                        i++;
                    }
                    continue;
                }
                positional.Add(current);
            }
            return positional.ToArray();
        }

        private static string ExtractDeepgramTranscript(string payload, out bool isFinal)
        {
            isFinal = false;
            Dictionary<string, object> root;
            try
            {
                root = Json.Deserialize<Dictionary<string, object>>(payload);
            }
            catch (ArgumentException ex)
            {
                Console.WriteLine("Deepgram payload parsefout: " + ex.Message);
                return null;
            }
            catch (InvalidOperationException ex)
            {
                Console.WriteLine("Deepgram payload parsefout: " + ex.Message);
                return null;
            }

            if (root == null) return null;

            object typeObject;
            if (!root.TryGetValue("type", out typeObject) || !"Results".Equals(typeObject as string, StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            object finalObject;
            if (root.TryGetValue("is_final", out finalObject))
            {
                bool parsedFinal;
                if (bool.TryParse(Convert.ToString(finalObject), out parsedFinal))
                {
                    isFinal = parsedFinal;
                }
            }

            object channelObject;
            if (!root.TryGetValue("channel", out channelObject)) return null;
            var channel = channelObject as Dictionary<string, object>;
            if (channel == null) return null;

            object alternativesObject;
            if (!channel.TryGetValue("alternatives", out alternativesObject)) return null;
            var alternatives = alternativesObject as ArrayList;
            if (alternatives == null || alternatives.Count == 0) return null;

            var firstAlternative = alternatives[0] as Dictionary<string, object>;
            if (firstAlternative == null) return null;

            object transcriptObject;
            if (!firstAlternative.TryGetValue("transcript", out transcriptObject)) return null;
            return Convert.ToString(transcriptObject).Trim();
        }

        private static string GetAppendDelta(string alreadySent, string currentTranscript)
        {
            string sent = alreadySent ?? string.Empty;
            string current = currentTranscript ?? string.Empty;
            if (current.Length == 0) return string.Empty;
            if (string.Equals(sent, current, StringComparison.Ordinal)) return string.Empty;

            if (current.StartsWith(sent, StringComparison.Ordinal))
            {
                return current.Substring(sent.Length);
            }

            int overlap = 0;
            int maxOverlap = Math.Min(sent.Length, current.Length);
            for (int i = maxOverlap; i > 0; i--)
            {
                if (string.Compare(sent, sent.Length - i, current, 0, i, StringComparison.OrdinalIgnoreCase) == 0)
                {
                    overlap = i;
                    break;
                }
            }

            if (overlap > 0)
            {
                return current.Substring(overlap);
            }

            return " " + current;
        }

        private static async Task<bool> Login()
        {
            var body = Json.Serialize(new Dictionary<string, string> { { "username", username }, { "password", password } });
            var response = await http.PostAsync("/api/auth/login", new StringContent(body, Encoding.UTF8, "application/json"));
            if (!response.IsSuccessStatusCode) return false;

            var result = Json.Deserialize<Dictionary<string, object>>(await response.Content.ReadAsStringAsync());
            object value;
            token = result.TryGetValue("token", out value) ? value as string : null;
            return !string.IsNullOrEmpty(token);
        }

        private static async Task Logout()
        {
            var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
            request.Headers.Add("X-Auth-Token", token);
            await http.SendAsync(request);
        }

        // Empties the text on the server and in all open pages; retries once with a fresh login like Append
        private static async Task<bool> Clear()
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var request = new HttpRequestMessage(HttpMethod.Post, "/api/kerkonline/clear");
                request.Headers.Add("X-Auth-Token", token);

                var response = await http.SendAsync(request);
                if (response.IsSuccessStatusCode) return true;
                if (response.StatusCode != HttpStatusCode.Unauthorized || !await Login()) return false;
            }
            return false;
        }

        // Retries once with a fresh login when the token is no longer valid (e.g. server restart)
        private static async Task<bool> Append(string text)
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var request = new HttpRequestMessage(HttpMethod.Post, "/api/kerkonline/append");
                request.Headers.Add("X-Auth-Token", token);
                request.Content = new StringContent(Json.Serialize(new Dictionary<string, string> { { "text", text } }), Encoding.UTF8, "application/json");

                var response = await http.SendAsync(request);
                if (response.IsSuccessStatusCode) return true;
                if (response.StatusCode != HttpStatusCode.Unauthorized || !await Login()) return false;
            }
            return false;
        }

        private static string ReadPassword()
        {
            var sb = new StringBuilder();
            ConsoleKeyInfo key;
            while ((key = Console.ReadKey(true)).Key != ConsoleKey.Enter)
            {
                if (key.Key == ConsoleKey.Backspace)
                {
                    if (sb.Length > 0) sb.Length--;
                }
                else if (!char.IsControl(key.KeyChar))
                {
                    sb.Append(key.KeyChar);
                }
            }
            Console.WriteLine();
            return sb.ToString();
        }

        private sealed class AppConfig
        {
            public string BaseUrl { get; set; }
            public string Username { get; set; }
            public string Password { get; set; }
            public string DeepgramApiKey { get; set; }
            public int MicrophoneIndex { get; set; }
            public bool? SendPartialsToServer { get; set; }
            public string DeepgramModel { get; set; }
        }
    }
}
