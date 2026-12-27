namespace NzbDrone.Common.EnvironmentInfo
{
    /// <summary>
    /// This program is a modified build of Radarr. The Radarr servers for updates,
    /// notices, usage data and error reports are only for official builds.
    /// </summary>
    public static class ModifiedBuild
    {
        public const string Name = "radarr-multifile";

        public static bool UsesOfficialServices => false;
    }
}
