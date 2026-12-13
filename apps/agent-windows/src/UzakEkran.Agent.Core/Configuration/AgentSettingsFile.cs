using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UzakEkran.Agent.Core.Configuration;

/// <summary>
/// Small edits to the agent's appsettings.json that keep every other setting.
/// </summary>
public static class AgentSettingsFile
{
    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        // A local file: keep Turkish characters and paths readable.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// Sets Agent:EnrollmentKey in the settings file at <paramref name="path"/>, creating
    /// the file or the "Agent" section when missing. Configuration keys are
    /// case-insensitive (the setup wizard writes "enrollmentKey"), so an existing key is
    /// replaced whatever its case: two spellings of one key make the configuration
    /// loader throw. Comments in the file are not kept.
    /// </summary>
    public static void SetEnrollmentKey(string path, string enrollmentKey)
    {
        ArgumentNullException.ThrowIfNull(enrollmentKey);

        JsonObject root;
        if (File.Exists(path))
        {
            var text = File.ReadAllText(path);
            root = string.IsNullOrWhiteSpace(text)
                ? new JsonObject()
                : JsonNode.Parse(text, documentOptions: ReadOptions) as JsonObject
                  ?? throw new InvalidDataException($"{path} is not a JSON object");
        }
        else
        {
            root = new JsonObject();
        }

        var sectionName = FindKey(root, "Agent") ?? "Agent";
        if (root[sectionName] is not JsonObject agent)
        {
            agent = new JsonObject();
            root[sectionName] = agent;
        }

        var keyName = FindKey(agent, "EnrollmentKey") ?? "EnrollmentKey";
        agent[keyName] = enrollmentKey.Trim();

        // Write next to the file and swap it in, so a crash cannot leave half a file.
        var temp = path + ".tmp";
        File.WriteAllText(temp, root.ToJsonString(WriteOptions));
        File.Move(temp, path, overwrite: true);
    }

    private static string? FindKey(JsonObject obj, string name)
    {
        foreach (var (key, _) in obj)
        {
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
            {
                return key;
            }
        }
        return null;
    }
}
