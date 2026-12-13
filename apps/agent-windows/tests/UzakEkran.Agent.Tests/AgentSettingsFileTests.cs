using System.Text.Json;
using UzakEkran.Agent.Core.Configuration;
using Xunit;

namespace UzakEkran.Agent.Tests;

public class AgentSettingsFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "uzek-settings-" + Guid.NewGuid().ToString("N"));
    private string SettingsPath => Path.Combine(_dir, "appsettings.json");

    public AgentSettingsFileTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void WizardFile_KeyIsReplaced_InItsOwnCase_OtherSettingsKept()
    {
        // The setup wizard writes camelCase property names.
        File.WriteAllText(SettingsPath, """
            {
              "Agent": {
                "nodeId": "PCBUROPC-1a2b3c4d",
                "controlPlaneUrl": "http://100.79.207.62:8080",
                "enrollmentKey": "",
                "privateKey": "abc",
                "logging": { "directory": "C:\\ProgramData\\UzakEkran\\Logs" }
              }
            }
            """);

        AgentSettingsFile.SetEnrollmentKey(SettingsPath, " yeni-anahtar-0123456789 ");

        using var doc = JsonDocument.Parse(File.ReadAllText(SettingsPath));
        var agent = doc.RootElement.GetProperty("Agent");
        var keys = agent.EnumerateObject()
            .Where(p => p.Name.Equals("EnrollmentKey", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Single(keys); // two spellings would make the configuration loader throw
        Assert.Equal("enrollmentKey", keys[0].Name);
        Assert.Equal("yeni-anahtar-0123456789", keys[0].Value.GetString());
        Assert.Equal("PCBUROPC-1a2b3c4d", agent.GetProperty("nodeId").GetString());
        Assert.Equal("abc", agent.GetProperty("privateKey").GetString());
        Assert.Equal(@"C:\ProgramData\UzakEkran\Logs", agent.GetProperty("logging").GetProperty("directory").GetString());
        Assert.False(File.Exists(SettingsPath + ".tmp"));
    }

    [Fact]
    public void FileWithCommentsAndNoKey_GetsPascalCaseKey()
    {
        File.WriteAllText(SettingsPath, """
            {
              // yorum
              "Agent": {
                "NodeId": "pc-1",
              },
            }
            """);

        AgentSettingsFile.SetEnrollmentKey(SettingsPath, "anahtar-0123456789");

        using var doc = JsonDocument.Parse(File.ReadAllText(SettingsPath));
        var agent = doc.RootElement.GetProperty("Agent");
        Assert.Equal("anahtar-0123456789", agent.GetProperty("EnrollmentKey").GetString());
        Assert.Equal("pc-1", agent.GetProperty("NodeId").GetString());
    }

    [Fact]
    public void MissingFileOrSection_IsCreated()
    {
        AgentSettingsFile.SetEnrollmentKey(SettingsPath, "anahtar-0123456789");
        using (var doc = JsonDocument.Parse(File.ReadAllText(SettingsPath)))
        {
            Assert.Equal("anahtar-0123456789", doc.RootElement.GetProperty("Agent").GetProperty("EnrollmentKey").GetString());
        }

        File.WriteAllText(SettingsPath, """{ "Logging": { "LogLevel": { "Default": "Information" } } }""");
        AgentSettingsFile.SetEnrollmentKey(SettingsPath, "ikinci-anahtar-0123456789");
        using (var doc = JsonDocument.Parse(File.ReadAllText(SettingsPath)))
        {
            Assert.Equal("ikinci-anahtar-0123456789", doc.RootElement.GetProperty("Agent").GetProperty("EnrollmentKey").GetString());
            Assert.Equal("Information", doc.RootElement.GetProperty("Logging").GetProperty("LogLevel").GetProperty("Default").GetString());
        }
    }

    [Fact]
    public void TurkishText_IsWrittenAsIs()
    {
        File.WriteAllText(SettingsPath, """{ "Agent": { "NodeName": "Çalışma Odası" } }""");

        AgentSettingsFile.SetEnrollmentKey(SettingsPath, "anahtar-0123456789");

        Assert.Contains("Çalışma Odası", File.ReadAllText(SettingsPath));
    }
}
