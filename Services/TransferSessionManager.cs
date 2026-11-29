using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LensDrop.Services
{
    public static class TransferSessionManager
    {
        private class SessionState
        {
            public string Signature { get; set; } = string.Empty;
            public List<string> CompletedIds { get; set; } = new();
        }

        private static string SessionFilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LensDrop",
            "transfer_session.json"
        );

        public static string BuildSessionSignature(IEnumerable<string> itemKeys)
        {
            string joined = string.Join("|", itemKeys.OrderBy(x => x, StringComparer.Ordinal));
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(joined));
            return Convert.ToHexString(hash)[..16];
        }

        public static HashSet<string> GetCompletedIdsForSession(string sessionSignature)
        {
            try
            {
                if (!File.Exists(SessionFilePath))
                    return new HashSet<string>(StringComparer.Ordinal);

                var state = JsonSerializer.Deserialize<SessionState>(File.ReadAllText(SessionFilePath));
                if (state == null || !string.Equals(state.Signature, sessionSignature, StringComparison.Ordinal))
                {
                    ResetSession(sessionSignature);
                    return new HashSet<string>(StringComparer.Ordinal);
                }

                return new HashSet<string>(state.CompletedIds, StringComparer.Ordinal);
            }
            catch
            {
                return new HashSet<string>(StringComparer.Ordinal);
            }
        }

        private static void ResetSession(string sessionSignature)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(SessionFilePath)!);
                var state = new SessionState { Signature = sessionSignature };
                File.WriteAllText(SessionFilePath, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        public static void MarkItemCompleted(string sessionSignature, string itemKey)
        {
            try
            {
                var completed = GetCompletedIdsForSession(sessionSignature);
                completed.Add(itemKey);

                Directory.CreateDirectory(Path.GetDirectoryName(SessionFilePath)!);
                var state = new SessionState
                {
                    Signature = sessionSignature,
                    CompletedIds = completed.OrderBy(x => x, StringComparer.Ordinal).ToList()
                };
                File.WriteAllText(SessionFilePath, JsonSerializer.Serialize(state, new JsonSerializerOptions { WriteIndented = true }));
            }
            catch { }
        }

        public static void ClearSession()
        {
            try
            {
                if (File.Exists(SessionFilePath))
                    File.Delete(SessionFilePath);
            }
            catch { }
        }
    }
}
