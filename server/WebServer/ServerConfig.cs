using System;
using System.IO;
using Newtonsoft.Json.Linq;

// Settings and secrets live outside the repository so they are never committed
internal static class ServerConfig
{
    public const string Path = @"c:\caddy\pgad.json";

    private static readonly JObject values = Load();

    private static JObject Load()
    {
        try
        {
            if (File.Exists(Path))
            {
                return JObject.Parse(File.ReadAllText(Path));
            }
            Console.WriteLine("Config: " + Path + " not found");
        }
        catch (Exception ex)
        {
            Console.WriteLine("Config error: " + ex.Message);
        }
        return new JObject();
    }

    public static string Get(string name)
    {
        var value = (string)values[name];
        return string.IsNullOrEmpty(value) ? null : value;
    }
}
