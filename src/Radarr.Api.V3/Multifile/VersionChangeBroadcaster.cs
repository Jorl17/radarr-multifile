using System;
using System.Collections.Generic;
using System.Linq;
using NzbDrone.Common.TPL;
using NzbDrone.Core.Datastore.Events;
using NzbDrone.Core.Messaging.Events;
using NzbDrone.Core.Multifile.Copies;
using NzbDrone.Core.Multifile.Storage;
using NzbDrone.SignalR;
using Radarr.Http;
using Radarr.Http.REST;

namespace Radarr.Api.V3.Multifile
{
    public class VersionChangeResource : RestResource
    {
        /// <summary>The movie whose versions changed, or 0 for the progress of the first scan and a change of the copies.</summary>
        public int MovieId { get; set; }
    }

    /// <summary>
    /// Sends the ids of changed movies to the open pages. We collect them for a
    /// moment, because one import changes several rows.
    /// </summary>
    public class VersionChangeBroadcaster : IHandle<ModelEvent<MultifileFile>>, IHandle<ModelEvent<MultifileState>>, IHandle<ModelEvent<MultifileCopy>>
    {
        private static readonly TimeSpan Delay = TimeSpan.FromSeconds(0.5);

        private readonly IBroadcastSignalRMessage _signalRBroadcaster;
        private readonly Debouncer _debouncer;
        private readonly HashSet<int> _changedMovieIds = new();

        public VersionChangeBroadcaster(IBroadcastSignalRMessage signalRBroadcaster)
        {
            _signalRBroadcaster = signalRBroadcaster;
            _debouncer = new Debouncer(Broadcast, Delay);
        }

        public void Handle(ModelEvent<MultifileFile> message)
        {
            Add(message.Model.OwnerId);
        }

        public void Handle(ModelEvent<MultifileState> message)
        {
            if (message.Model.Kind is MultifileStateKind.FirstScan or MultifileStateKind.VanishedFile or MultifileStateKind.Warning)
            {
                Add(message.Model.OwnerId);
            }
        }

        public void Handle(ModelEvent<MultifileCopy> message)
        {
            Add(0);
        }

        private void Add(int movieId)
        {
            if (!_signalRBroadcaster.IsConnected)
            {
                return;
            }

            lock (_changedMovieIds)
            {
                _changedMovieIds.Add(movieId);
            }

            _debouncer.Execute();
        }

        private void Broadcast()
        {
            List<int> movieIds;

            lock (_changedMovieIds)
            {
                movieIds = _changedMovieIds.ToList();
                _changedMovieIds.Clear();
            }

            foreach (var movieId in movieIds)
            {
                _signalRBroadcaster.BroadcastMessage(new SignalRMessage
                {
                    Name = "multifile",
                    Body = new ResourceChangeMessage<VersionChangeResource>(new VersionChangeResource { MovieId = movieId }, ModelAction.Updated),
                    Action = ModelAction.Updated
                });
            }
        }
    }
}
