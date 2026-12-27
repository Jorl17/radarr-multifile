using System;
using System.Collections.Generic;
using System.Linq;
using FluentAssertions;
using Moq;
using NUnit.Framework;
using NzbDrone.Common.Disk;
using NzbDrone.Core.Download;
using NzbDrone.Core.Download.Clients.QBittorrent;
using NzbDrone.Core.Multifile.Downloads;
using NzbDrone.Core.RemotePathMappings;
using NzbDrone.Core.Test.Framework;

namespace NzbDrone.Core.Test.Multifile
{
    [TestFixture]
    public class QBittorrentDetailsFixture : CoreTest<QBittorrent>
    {
        private const string Hash = "CBC2F069FE8BB2F544EAE707D75BCD3DE9DCF951";

        private List<QBittorrentTorrent> _torrents;

        [SetUp]
        public void SetUp()
        {
            _torrents = new List<QBittorrentTorrent> { CreateTorrent(Hash, "/downloads/Film") };

            Subject.Definition = new DownloadClientDefinition
            {
                Name = "Test",
                Settings = new QBittorrentSettings { Host = "127.0.0.1", MovieCategory = "movies", MovieImportedCategory = "imported" }
            };

            var proxy = Mocker.GetMock<IQBittorrentProxy>();
            proxy.Setup(p => p.GetConfig(It.IsAny<QBittorrentSettings>())).Returns(new QBittorrentPreferences());
            proxy.Setup(p => p.GetTorrents(It.IsAny<QBittorrentSettings>()))
                .Returns<QBittorrentSettings>(s => _torrents.Where(t => s.MovieCategory == null || t.Category == s.MovieCategory).ToList());
            proxy.Setup(p => p.GetTorrentFiles(It.IsAny<string>(), It.IsAny<QBittorrentSettings>()))
                .Returns(new List<QBittorrentTorrentFile> { new QBittorrentTorrentFile { Name = "Film/film.mkv" } });

            Mocker.GetMock<IQBittorrentProxySelector>()
                .Setup(s => s.GetProxy(It.IsAny<QBittorrentSettings>(), It.IsAny<bool>()))
                .Returns(proxy.Object);

            Mocker.GetMock<IRemotePathMappingService>()
                .Setup(s => s.RemapRemoteToLocal(It.IsAny<string>(), It.IsAny<OsPath>()))
                .Returns<string, OsPath>((_, path) => path);
        }

        [Test]
        public void should_report_the_completion_time_and_the_files()
        {
            var completedAt = new DateTime(2025, 3, 4, 5, 6, 7, DateTimeKind.Utc);
            _torrents[0].CompletionOn = new DateTimeOffset(completedAt).ToUnixTimeSeconds();

            var details = GetDetails();

            details.CompletedAt.Should().Be(completedAt);
            details.Files.Should().Equal("/downloads/Film/film.mkv");
            details.SharesFiles.Should().BeFalse();
        }

        [TestCase(0)]
        [TestCase(-1)]
        [TestCase(uint.MaxValue)]
        [TestCase(uint.MaxValue - 1L)]
        [TestCase(long.MaxValue)]
        public void should_not_know_the_completion_time(long completionOn)
        {
            _torrents[0].CompletionOn = completionOn;

            GetDetails().CompletedAt.Should().BeNull();
        }

        [TestCase("/downloads/Film", true)]
        [TestCase("/downloads/Film/film.mkv", true)]
        [TestCase("/downloads", true)]
        [TestCase("/downloads/Film 2", false)]
        [TestCase("", null)]
        public void should_find_other_torrents_with_the_same_files(string otherPath, bool? expected)
        {
            _torrents.Add(CreateTorrent("AAAA", otherPath, "another category"));

            GetDetails().SharesFiles.Should().Be(expected);
        }

        [Test]
        public void should_know_nothing_about_a_torrent_that_is_gone()
        {
            _torrents.Clear();

            var details = GetDetails();

            details.Files.Should().BeNull();
            details.SharesFiles.Should().BeNull();
            details.CompletedAt.Should().BeNull();
        }

        [Test]
        public void should_list_the_downloads_in_the_category_for_imported_downloads()
        {
            _torrents[0].Category = "imported";

            Subject.GetItems().Should().BeEmpty();
            ((IReportDownloadDetails)Subject).GetImportedItems().Single().DownloadId.Should().Be(Hash);
        }

        private DownloadDetails GetDetails()
        {
            return ((IReportDownloadDetails)Subject).GetDetails(new DownloadClientItem { DownloadId = Hash });
        }

        private static QBittorrentTorrent CreateTorrent(string hash, string path, string category = "movies")
        {
            return new QBittorrentTorrent
            {
                Hash = hash,
                Name = "Film",
                State = "stalledUP",
                Progress = 1,
                Category = category,
                SavePath = "/downloads",
                ContentPath = path
            };
        }
    }
}
