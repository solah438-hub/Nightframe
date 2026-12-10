namespace Nightframe;

internal static class IntegrationSecrets
{
    internal static string Read(string name) => TmdbConnection.Read("Nightframe/" + name);
    internal static void Save(string name, string value) => TmdbConnection.Save(value, "Nightframe/" + name);
}
