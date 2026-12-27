using System;
using System.Collections.Generic;
using System.Linq;
using DryIoc;
using Moq;
using NzbDrone.Core.Configuration;
using NzbDrone.Core.ImportLists;
using NzbDrone.Core.ImportLists.ImportListMovies;
using NzbDrone.Core.Messaging.Commands;

namespace NzbDrone.Core.Test.Multifile
{
    public sealed partial class RandomSequence
    {
        private readonly List<ImportListMovie> _listMovies = new List<ImportListMovie>();

        /// <summary>A movie needs no other changes than the shared ones.</summary>
        private static List<(int Weight, string Name, Action Act)> GetAppChanges()
        {
            return new List<(int Weight, string Name, Action Act)>();
        }

        /// <summary>A movie always has the one item of its files.</summary>
        private static bool HasMissingItem(string path)
        {
            return false;
        }

        private void ReplaceServices(IContainer container)
        {
            var lists = new Mock<IFetchAndParseImportList>();
            lists.Setup(l => l.Fetch()).Returns(() => new ImportListFetchResult(_listMovies.ToList(), false) { SyncedLists = 1 });

            var factory = new Mock<IImportListFactory>();
            factory.Setup(f => f.Enabled(It.IsAny<bool>())).Returns(new List<IImportList> { Mock.Of<IImportList>() });
            factory.Setup(f => f.Get(It.IsAny<int>())).Returns(new ImportListDefinition());

            container.RegisterInstance(factory.Object, IfAlreadyRegistered.Replace);
            container.RegisterInstance(lists.Object, IfAlreadyRegistered.Replace);
        }

        /// <summary>Sync a list that contains every movie except this one.</summary>
        private void SyncLists()
        {
            Log(_owner.Path);
            _listMovies.Clear();
            _listMovies.AddRange(_app.GetOwners().Where(m => m.Id != _owner.Id).Select(m => new ImportListMovie { TmdbId = m.TmdbId, Title = m.Title }));
            _app.Get<IConfigService>().ListSyncLevel = "removeAndDelete";
            RemoveOwners(new List<int> { _owner.Id }, () =>
            {
                _app.Get<IExecute<ImportListSyncCommand>>().Execute(new ImportListSyncCommand());
                _app.WaitUntilIdle();
            });
        }
    }
}
