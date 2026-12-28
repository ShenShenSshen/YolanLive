using YolanLive.Core.Interface;
using YolanLive.Core.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using YolanLive.WinUI.Helper;
using System.Windows.Input;

namespace YolanLive.WinUI.ViewModels
{
    public class LiveRoomVM : BaseViewModel
    {
        public event EventHandler<string> ChangedPlayUrl;
        internal event Action<string> PlaybackProblem;
        private void Problem(string message)
        {
            if (PlaybackProblem != null) PlaybackProblem(message);
            else Utils.ShowMessageToast(message);
        }
        internal void SelectRecoveryLine(PlayurlLine line)
        {
            suppressPlayback = true;
            try { CurrentLine = line; }
            finally { suppressPlayback = false; }
        }
        private string loadingStage = "";
        public string LoadingStage
        {
            get => loadingStage;
            private set { if (loadingStage == value) return; loadingStage = value; DoPropertyChanged(nameof(LoadingStage)); }
        }
        public LiveRoomVM()
        {
            AddFavoriteCommand = new RelayCommand(AddFavorite);
            RemoveFavoriteCommand = new RelayCommand(RemoveFavorite);

        }
        public ICommand AddFavoriteCommand { get; set; }
        public ICommand RemoveFavoriteCommand { get; set; }



        ILiveSite Site;

        private string _siteLogo = "ms-appx:///Assets/Placeholder/Placeholder1x1.png";

        public string SiteLogo
        {
            get { return _siteLogo; }
            set { _siteLogo = value; DoPropertyChanged("SiteLogo"); }
        }

        private string _siteName;
        public string SiteName
        {
            get { return _siteName; }
            set { _siteName = value; DoPropertyChanged("SiteName"); }
        }

        private bool _isFavorite = false;
        public bool IsFavorite
        {
            get { return _isFavorite; }
            set { _isFavorite = value; DoPropertyChanged("IsFavorite"); }
        }

        private long? FavoriteID { get; set; }

        object RoomId;
        public LiveRoomDetail detail { get; set; }

        private long _Online = 0;
        public long Online
        {
            get { return _Online; }
            set { _Online = value; DoPropertyChanged("Online"); }
        }
        private string _RoomID;

        public string RoomID
        {
            get { return _RoomID; }
            set { _RoomID = value; DoPropertyChanged("RoomID"); }
        }


        private string _photo = "ms-appx:///Assets/Placeholder/Placeholder1x1.png";
        public string Photo
        {
            get { return _photo; }
            set { _photo = value; DoPropertyChanged("Photo"); }
        }

        private string _name;
        public string Name
        {
            get { return _name; }
            set { _name = value; DoPropertyChanged("Name"); }
        }
        private string _title;
        public string Title
        {
            get { return _title; }
            set { _title = value; DoPropertyChanged("Title"); }
        }
        private bool _living = true;

        public bool Living
        {
            get { return _living; }
            set { _living = value; DoPropertyChanged("Living"); }
        }


        private List<LivePlayQuality> qualities;
        public List<LivePlayQuality> Qualities
        {
            get { return qualities; }
            set { qualities = value; DoPropertyChanged("Qualities"); }
        }

        private LivePlayQuality currentQuality;
        private LivePlayQuality readyQuality;
        private bool suppressPlayback;
        private int loadGeneration, urlGeneration;
        private CancellationTokenSource loadCancellation, urlCancellation;
        public LivePlayQuality CurrentQuality
        {
            get { return currentQuality; }
            set
            {
                if (value == null || value == currentQuality)
                {
                    return;
                }
                currentQuality = value;
                DoPropertyChanged("CurrentQuality");
                if (!suppressPlayback) LoadPlayUrl();
            }

        }

        private List<PlayurlLine> lines;
        public List<PlayurlLine> Lines
        {
            get { return lines; }
            set { lines = value; DoPropertyChanged("Lines"); }
        }


        private PlayurlLine currentLine;
        public PlayurlLine CurrentLine
        {
            get { return currentLine; }
            set
            {
                if (value == null || value == currentLine)
                {
                    return;
                }
                currentLine = value;
                DoPropertyChanged("CurrentLine");
                if (!suppressPlayback) ChangedPlayUrl?.Invoke(this, value.Url);
            }

        }


        public async void LoadData(ILiveSite site, object roomId) => await LoadDataAsync(site, roomId);
        internal async void LoadData(ILiveSite site, object roomId, RandomRoomSelection prepared)
            => await LoadDataAsync(site, roomId, prepared: prepared);
        internal async Task LoadDataAsync(ILiveSite site, object roomId, CancellationToken cancellationToken = default, RandomRoomSelection prepared = null)
        {
            CancelPendingPlayback();
            var generation = ++loadGeneration;
            var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            operation.CancelAfter(TimeSpan.FromSeconds(40));
            loadCancellation = operation;
            try
            {
                operation.Token.ThrowIfCancellationRequested();
                Loading = true;
                Site = site;
                RoomID = roomId?.ToString();
                detail = null;
                readyQuality = currentQuality = null;
                currentLine = null;
                Qualities = null;
                Lines = null;
                DoPropertyChanged(nameof(CurrentQuality));
                DoPropertyChanged(nameof(CurrentLine));
                Photo = "";

                RoomId = roomId;
                LoadingStage = "正在获取直播间…";
                var result = prepared?.GetFreshDetail(site, roomId) ?? await site.GetRoomDetail(roomId, operation.Token).WaitAsync(operation.Token);
                if (generation != loadGeneration) return;
                operation.Token.ThrowIfCancellationRequested();
                ApplyRoomDetail(result);

                if (detail.Status)
                {
                    LoadingStage = "正在读取画质…";
                    var qualities = await site.GetPlayQuality(result, operation.Token).WaitAsync(operation.Token);
                    if (generation != loadGeneration) return;
                    operation.Token.ThrowIfCancellationRequested();
                    Qualities = qualities;
                    if (Qualities != null && Qualities.Count > 0)
                    {
                        suppressPlayback = true;
                        try { CurrentQuality = GetPreferredQuality(Site, Qualities); }
                        finally { suppressPlayback = false; }
                        await LoadPlayUrlAsync(operation.Token);
                        operation.Token.ThrowIfCancellationRequested();
                        if (generation != loadGeneration) return;
                    }
                    else Problem("平台没有返回可用画质，请稍后再试");
                }
                else Problem("主播暂未开播");
                RecordHistory();

            }
            catch (OperationCanceledException) when (operation.IsCancellationRequested)
            { if (generation == loadGeneration && !cancellationToken.IsCancellationRequested) Problem("房间加载超时，请重试"); }
            catch (Exception ex)
            {
                if (generation == loadGeneration) Problem(RequestErrorMessage.Report(ex, site.Name));
            }
            finally
            {
                if (generation == loadGeneration) { Loading = false; LoadingStage = ""; }
                if (loadCancellation == operation) loadCancellation = null;
                operation.Dispose();
            }
        }

        internal sealed record PreparedPlayback(LiveRoomDetail Detail, List<LivePlayQuality> Qualities,
            LivePlayQuality Quality, List<PlayurlLine> Lines);

        internal static async Task<PreparedPlayback> PreparePlaybackAsync(LiveRoomItem room, CancellationToken token)
        {
            var site = room.Source;
            var result = await site.GetRoomDetail(room.RoomID, token).WaitAsync(token);
            if (!result.Status || result.IsRecord) return null;
            var qualities = await site.GetPlayQuality(result, token).WaitAsync(token);
            var quality = GetPreferredQuality(site, qualities);
            if (quality == null) throw new InvalidOperationException("该直播间暂无可用画质");
            var urls = await site.GetPlayUrls(result, quality, token).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            return new(result, qualities, quality, BuildLines(urls.Where(url => !string.IsNullOrWhiteSpace(url))));
        }

        internal void CommitPreparedPlayback(LiveRoomItem room, PreparedPlayback prepared, PlayurlLine line)
        {
            CancelPendingPlayback();
            Site = room.Source;
            RoomId = room.RoomID;
            ApplyRoomDetail(prepared.Detail);
            suppressPlayback = true;
            try
            {
                Qualities = prepared.Qualities;
                CurrentQuality = readyQuality = prepared.Quality;
                Lines = prepared.Lines;
                CurrentLine = line;
            }
            finally { suppressPlayback = false; }
            RecordHistory();
        }

        private void ApplyRoomDetail(LiveRoomDetail result)
        {
            detail = result;
            RoomID = result.RoomID;
            Online = result.Online;
            Title = result.Title;
            SetWindowTitle();
            Name = result.UserName;
            MessageCenter.ChangeTitle(Title + " - " + Name, Site);
            Photo = result.UserAvatar ?? "";
            Living = result.Status;
            FavoriteID = DatabaseHelper.CheckFavorite(RoomID, Site.Name);
            IsFavorite = FavoriteID != null;
        }

        private void RecordHistory() => DatabaseHelper.AddHistory(new Models.HistoryItem
        {
            Photo = Photo, RoomID = RoomID, SiteName = Site.Name, UserName = Name
        });

        private static List<PlayurlLine> BuildLines(IEnumerable<string> urls) => urls
            .Select((url, index) => new PlayurlLine { Url = url, Name = "线路" + (index + 1) }).ToList();

        internal static LivePlayQuality GetPreferredQuality(ILiveSite site, List<LivePlayQuality> available)
        {
            var preference = SettingHelper.GetValue(SettingHelper.PREFERRED_QUALITY + site.Name, "");
            return available.FirstOrDefault(q => q.Quality == preference) ?? available.FirstOrDefault();
        }
        private void SetWindowTitle()
        {
            if (SettingHelper.GetValue(SettingHelper.NEW_WINDOW_LIVEROOM, false))
            {
                App.ActiveWindow.Title = $"{Title} - {SiteName}";
            }
        }

        private void AddFavorite()
        {
            if (Site == null || RoomID == null || RoomID == "0" || RoomID == "") return;
            DatabaseHelper.AddFavorite(new Models.FavoriteItem()
            {
                Photo = Photo,
                RoomID = RoomID,
                SiteName = Site.Name,
                UserName = Name
            });
            FavoriteID = DatabaseHelper.CheckFavorite(RoomID, Site.Name);
            IsFavorite = FavoriteID.HasValue;
            MessageCenter.UpdateFavorite();
        }
        private void RemoveFavorite()
        {
            if (Site == null || string.IsNullOrEmpty(RoomID)) return;
            FavoriteID = DatabaseHelper.CheckFavorite(RoomID, Site.Name);
            if (FavoriteID.HasValue) DatabaseHelper.DeleteFavorite(FavoriteID.Value);
            FavoriteID = null;
            IsFavorite = false;
            MessageCenter.UpdateFavorite();
        }

        public async void LoadPlayUrl() => await LoadPlayUrlAsync(rememberChoice: true);
        internal async Task LoadPlayUrlAsync(CancellationToken cancellationToken = default, bool rememberChoice = false)
        {
            urlCancellation?.Cancel();
            var operation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            operation.CancelAfter(TimeSpan.FromSeconds(25));
            urlCancellation = operation;
            var generation = ++urlGeneration;
            try
            {
                LoadingStage = "正在获取播放线路…";
                // Keep the current stream and line intact until the new request commits.
                var requested = CurrentQuality;
                var data = await Site.GetPlayUrls(detail, requested, operation.Token).WaitAsync(operation.Token);
                operation.Token.ThrowIfCancellationRequested();
                if (generation != urlGeneration) return;
                var valid = data.Where(url => !string.IsNullOrWhiteSpace(url)).ToList();
                if (valid.Count == 0)
                {
                    Problem("当前画质没有可用线路，请切换画质或重试");
                    return;
                }
                if (rememberChoice) SettingHelper.SetValue(SettingHelper.PREFERRED_QUALITY + Site.Name, requested.Quality, true);
                readyQuality = requested;
                Lines = BuildLines(valid);
                CurrentLine = Lines[0];
            }
            catch (OperationCanceledException) when (operation.IsCancellationRequested)
            { if (generation == urlGeneration && !cancellationToken.IsCancellationRequested) Problem("播放地址加载超时，请重试"); }
            catch (Exception ex)
            {
                if (generation == urlGeneration) Problem(RequestErrorMessage.Report(ex, Site.Name));
            }
            finally
            {
                if (generation == urlGeneration)
                {
                    if (rememberChoice && currentQuality != readyQuality)
                    {
                        currentQuality = readyQuality;
                        DoPropertyChanged(nameof(CurrentQuality));
                    }
                    LoadingStage = "";
                }
                if (urlCancellation == operation) urlCancellation = null;
                operation.Dispose();
            }




        }
        internal void CancelPendingPlayback() { loadGeneration++; urlGeneration++; loadCancellation?.Cancel(); urlCancellation?.Cancel(); Loading = false; LoadingStage = ""; }
        internal async Task<string> RefreshStreamAsync(CancellationToken cancellation)
        {
            if (Site == null || RoomId == null) throw new InvalidOperationException("没有正在播放的直播间");
            var generation = loadGeneration;
            var refreshed = await Site.GetRoomDetail(RoomId, cancellation).WaitAsync(cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (generation != loadGeneration) throw new OperationCanceledException(cancellation);
            Living = refreshed.Status;
            if (!Living) return null;
            var available = await Site.GetPlayQuality(refreshed, cancellation).WaitAsync(cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (generation != loadGeneration) throw new OperationCanceledException(cancellation);
            var quality = available.FirstOrDefault(q => q.Quality == CurrentQuality?.Quality);
            if (quality == null)
            {
                detail = refreshed;
                Qualities = available;
                readyQuality = currentQuality = null;
                currentLine = null;
                Lines = null;
                DoPropertyChanged(nameof(CurrentQuality));
                DoPropertyChanged(nameof(CurrentLine));
                throw new QualityUnavailableException();
            }
            var urls = await Site.GetPlayUrls(refreshed, quality, cancellation).WaitAsync(cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (generation != loadGeneration) throw new OperationCanceledException(cancellation);
            if (urls.Count == 0) throw new InvalidOperationException("平台未返回播放地址");
            urlGeneration++;
            detail = refreshed;
            suppressPlayback = true;
            try
            {
                Qualities = available;
                CurrentQuality = readyQuality = quality;
                Lines = BuildLines(urls);
                CurrentLine = Lines[0];
            }
            finally { suppressPlayback = false; }
            return urls[0];
        }
    }

    internal sealed class QualityUnavailableException : Exception { }

    public class PlayurlLine
    {
        public string Name { get; set; }
        public string Url { get; set; }
    }
}
