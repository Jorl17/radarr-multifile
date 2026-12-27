namespace NzbDrone.Core.Download.Clients.QBittorrent
{
    public partial class QBittorrent
    {
        private string GrabCategory => Settings.MovieCategory;
        private string ImportedCategory => Settings.MovieImportedCategory;

        private static void SetCategory(QBittorrentSettings settings, string category)
        {
            settings.MovieCategory = category;
        }
    }
}
