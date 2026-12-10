using System;
using System.ComponentModel;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Nightframe
{
    internal static class TmdbConnection
    {
        internal static readonly Uri Api = new Uri("https://api.themoviedb.org/3/");
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = Api, Timeout = TimeSpan.FromSeconds(15)
        };
        private const string Target = "Nightframe/TMDB";
        private const int Generic = 1;
        private const int NotFound = 1168;

        internal static string Normalize(string value)
        {
            value = value.Trim();
            return value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? value.Substring(7).Trim() : value;
        }

        internal static HttpRequestMessage CreateRequest(string path, string value)
        {
            var credential = Normalize(value);
            var apiKey = Regex.IsMatch(credential, @"\A[0-9a-fA-F]{32}\z");
            if (apiKey) path += (path.Contains("?") ? "&" : "?") + "api_key=" + Uri.EscapeDataString(credential);
            var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (!apiKey && credential.Length > 0)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", credential);
            return request;
        }

        internal static async Task<string> VerifyAsync(string credential)
        {
            if (!Regex.IsMatch(credential, @"\A(?:[a-fA-F0-9]{32}|[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+)\z") || credential.Length > 1000)
                return "Enter your TMDB API Key (v3 auth) or API Read Access Token.";
            try
            {
                using (var request = CreateRequest("configuration", credential))
                using (var response = await Client.SendAsync(request).ConfigureAwait(false))
                {
                    if (response.IsSuccessStatusCode) return "";
                    if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                        return "TMDB rejected this credential. Copy it again from your account’s API settings.";
                    if ((int)response.StatusCode == 429) return "TMDB is limiting requests. Wait a moment and try again.";
                    return "TMDB could not verify the credential right now. Try again shortly.";
                }
            }
            catch (HttpRequestException) { return "Could not reach TMDB. Check your internet connection and try again."; }
            catch (TaskCanceledException) { return "TMDB did not respond in time. Try again."; }
        }

        internal static string Read(string target = Target)
        {
            IntPtr pointer;
            if (!CredRead(target, Generic, 0, out pointer)) return "";
            try
            {
                var entry = Marshal.PtrToStructure<Credential>(pointer);
                return Marshal.PtrToStringUni(entry.Blob, entry.Size / 2) ?? "";
            }
            finally { CredFree(pointer); }
        }

        internal static void Save(string value, string target = Target)
        {
            if (value.Length == 0)
            {
                if (!CredDelete(target, Generic, 0) && Marshal.GetLastWin32Error() != NotFound)
                    throw new Win32Exception();
                return;
            }
            var blob = Marshal.StringToCoTaskMemUni(value);
            try
            {
                var entry = new Credential { Type = Generic, TargetName = target, Blob = blob,
                    Size = Encoding.Unicode.GetByteCount(value), Persist = 2, UserName = "TMDB" };
                if (!CredWrite(ref entry, 0)) throw new Win32Exception();
            }
            finally { Marshal.ZeroFreeCoTaskMemUnicode(blob); }
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct Credential
        {
            public int Flags, Type;
            public string TargetName, Comment;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
            public int Size;
            public IntPtr Blob;
            public int Persist, AttributeCount;
            public IntPtr Attributes;
            public string TargetAlias, UserName;
        }

        [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredRead(string name, int type, int flags, out IntPtr entry);
        [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredWrite(ref Credential entry, int flags);
        [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CredDelete(string name, int type, int flags);
        [DllImport("advapi32.dll")]
        private static extern void CredFree(IntPtr entry);
    }
}
