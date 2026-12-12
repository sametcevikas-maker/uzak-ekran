using System.Text;

namespace UzakEkran.Agent.Mesh;

/// <summary>The node token file that meshd reads before each control plane request.</summary>
public static class TokenFile
{
    /// <summary>
    /// Writes <paramref name="token"/> if it differs from the file's content. The new
    /// content is written next to the file and moved over it, so meshd never reads a
    /// half-written token. Returns true when the file changed.
    /// </summary>
    public static bool Write(string path, string token)
    {
        token = token.Trim();
        if (token.Length == 0)
        {
            throw new ArgumentException("empty token", nameof(token));
        }
        try
        {
            if (File.Exists(path) && File.ReadAllText(path).Trim() == token)
            {
                return false;
            }
        }
        catch (IOException)
        {
            // Being replaced right now; write it anyway.
        }
        var tmp = path + ".new";
        File.WriteAllText(tmp, token + "\n", new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
        return true;
    }
}
