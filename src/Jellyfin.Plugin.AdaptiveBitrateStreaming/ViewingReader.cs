using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Common.Net;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Dlna;
using MediaBrowser.Model.Dto;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.Session;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Plugin.AdaptiveBitrateStreaming;

/// <summary>Collects the facts about a request that <see cref="Rules"/> and <see cref="Ladder"/> need.</summary>
/// <param name="library">Finds films.</param>
/// <param name="sources">Finds the files of a film.</param>
/// <param name="users">Finds users.</param>
/// <param name="network">Knows which addresses are at home.</param>
/// <param name="config">Jellyfin's settings.</param>
/// <param name="playbacks">The running encodes.</param>
public sealed class ViewingReader(
    ILibraryManager library,
    IMediaSourceManager sources,
    IUserManager users,
    INetworkManager network,
    IServerConfigurationManager config,
    Playbacks playbacks)
{
    /// <summary>Video problems for which Jellyfin re-encodes the picture. The other reasons only concern sound or container.</summary>
    private const TranscodeReason PictureReasons =
        TranscodeReason.VideoCodecNotSupported | TranscodeReason.SubtitleCodecNotSupported | TranscodeReason.VideoProfileNotSupported
        | TranscodeReason.VideoRangeTypeNotSupported | TranscodeReason.VideoLevelNotSupported | TranscodeReason.VideoResolutionNotSupported
        | TranscodeReason.VideoBitDepthNotSupported | TranscodeReason.VideoFramerateNotSupported | TranscodeReason.VideoRotationNotSupported
        | TranscodeReason.RefFramesNotSupported | TranscodeReason.AnamorphicVideoNotSupported | TranscodeReason.InterlacedVideoNotSupported
        | TranscodeReason.VideoBitrateNotSupported;

    /// <summary>Returns who sent a request, and for which film.</summary>
    /// <param name="context">The request.</param>
    /// <returns>The viewer, or null when the access token belongs to no user.</returns>
    public static Owner? OwnerOf(ActionExecutingContext context)
        => UserId(context.HttpContext) is { } user
            ? new Owner(user, context.HttpContext.User.FindFirst("Jellyfin-DeviceId")?.Value ?? string.Empty, Argument<Guid>(context, "itemId"))
            : null;

    /// <summary>Returns the user the access token belongs to.</summary>
    /// <param name="http">The request.</param>
    /// <returns>The user, or null for an API key.</returns>
    public static Guid? UserId(HttpContext http)
        => Guid.TryParse(http.User.FindFirst("Jellyfin-UserId")?.Value, out var id) && id != Guid.Empty ? id : null;

    /// <summary>Returns an argument of the action, or the type's default when it is absent.</summary>
    /// <typeparam name="T">The argument's type.</typeparam>
    /// <param name="context">The request.</param>
    /// <param name="name">The argument's name.</param>
    /// <returns>The value.</returns>
    public static T? Argument<T>(ActionExecutingContext context, string name)
        => context.ActionArguments.TryGetValue(name, out var value) && value is T typed ? typed : default;

    /// <summary>Returns the speed an app reported, looking where Jellyfin looks.</summary>
    /// <param name="address">The value in the request's address.</param>
    /// <param name="body">The value in the request's body.</param>
    /// <param name="profile">The app's device profile. Jellyfin fills in a speed when the app leaves it out, which doesn't count.</param>
    /// <returns>The speed in bits per second, or null when the app reported none.</returns>
    public static int? ReportedSpeed(int? address, int? body, DeviceProfile? profile)
        => address ?? body ?? (profile?.MaxStreamingBitrate == new DeviceProfile().MaxStreamingBitrate ? null : profile?.MaxStreamingBitrate);

    /// <summary>Reads the request an app sends when someone presses Play.</summary>
    /// <param name="context">A request for GetPostedPlaybackInfo.</param>
    /// <returns>
    /// The facts for each version of the film that the app may end up with. Jellyfin decides later whether it re-encodes the film. Only a film above the reported speed is certain to be.
    /// </returns>
    public IReadOnlyList<Viewing> FromPlaybackInfo(ActionExecutingContext context)
    {
        // the body's type lives in Jellyfin.Api, which plugins can't reference
        context.ActionArguments.TryGetValue("playbackInfoDto", out var body);
        T? Sent<T>(string property) => body?.GetType().GetProperty(property)?.GetValue(body) is T value ? value : default;

        var profile = Sent<DeviceProfile>("DeviceProfile");
        var transcoding = (profile?.TranscodingProfiles ?? []).Where(p => p.Type == DlnaProfileType.Video && p.Context == EncodingContext.Streaming).ToList();
        var speed = ReportedSpeed(Argument<int?>(context, "maxStreamingBitrate"), Sent<int?>("MaxStreamingBitrate"), profile);
        return FilmsOf(context, Argument<string>(context, "mediaSourceId") ?? Sent<string>("MediaSourceId")).Select(film => Describe(
            context,
            film,
            Argument<string>(context, "liveStreamId") ?? Sent<string>("LiveStreamId"),
            transcoding.Count > 0 && transcoding.TrueForAll(p => p.Protocol == MediaStreamProtocol.hls),
            speed,
            speed < film?.TotalBitrate)).ToList();
    }

    /// <summary>Reads the request for the list of qualities.</summary>
    /// <param name="context">A request for GetMasterHlsVideoPlaylist.</param>
    /// <returns>The facts.</returns>
    public Viewing FromPlaylist(ActionExecutingContext context)
    {
        // Jellyfin split the reported speed into these two, after applying its own limits
        var video = Argument<int?>(context, "videoBitRate");
        var speed = video + (Argument<int?>(context, "audioBitRate") ?? 0);
        Enum.TryParse<TranscodeReason>(Argument<string>(context, "transcodeReasons"), true, out var reasons);
        var film = FilmsOf(context, Argument<string>(context, "mediaSourceId"))[0];
        return Describe(
            context,
            film,
            Argument<string>(context, "liveStreamId"),
            true,
            speed,
            video < film?.VideoBitrate || (reasons & PictureReasons) != 0 || Argument<bool?>(context, "allowVideoStreamCopy") == false);
    }

    /// <summary>Returns Jellyfin's bitrate limit for an outside viewer.</summary>
    /// <param name="context">The request.</param>
    /// <returns>The limit in bits per second, or null when there is none.</returns>
    public int? LimitOf(ActionExecutingContext context)
    {
        var limit = UserOf(context)?.RemoteClientBitrateLimit is { } own and > 0 ? own : config.Configuration.RemoteClientBitrateLimit;
        return limit > 0 ? limit : null;
    }

    private User? UserOf(ActionExecutingContext context) => UserId(context.HttpContext) is { } id ? users.GetUserById(id) : null;

    private Viewing Describe(ActionExecutingContext context, Film? film, string? liveStreamId, bool usesHls, int? speed, bool transcodedAnyway)
    {
        var user = UserOf(context);
        var encoding = config.GetEncodingOptions();
        return new Viewing(
            App: context.HttpContext.User.FindFirst("Jellyfin-Client")?.Value,
            AtHome: network.IsInLocalNetwork(context.HttpContext.GetNormalizedRemoteIP()),
            IsLive: !string.IsNullOrEmpty(liveStreamId),
            MayTranscode: user is not null && user.HasPermission(PermissionKind.EnableVideoPlaybackTranscoding) && user.HasPermission(PermissionKind.EnableAudioPlaybackTranscoding),
            UsesHls: usesHls,
            Speed: speed,
            Film: film,
            ToneMapping: encoding.EnableTonemapping || encoding.EnableVppTonemapping || encoding.EnableVideoToolboxTonemapping,
            HardwareEncoding: encoding.HardwareAccelerationType != HardwareAccelerationType.none && encoding.EnableHardwareEncoding,
            TranscodedAnyway: transcodedAnyway,
            ServerBusy: OwnerOf(context) is { } owner && playbacks.EncodesBesides(owner) >= Settings.EncodesPerServer);
    }

    /// <summary>Gets the plugin's settings, within their valid ranges.</summary>
    public static PluginConfiguration Settings => (Plugin.Instance?.Configuration ?? new PluginConfiguration()).Clamped();

    /// <summary>Returns the version of the film that was asked for, or all of them. Null stands for one that can't be read.</summary>
    private List<Film?> FilmsOf(ActionExecutingContext context, string? sourceId)
    {
        if (library.GetItemById(Argument<Guid>(context, "itemId")) is not Video video)
        {
            return [null];
        }

        var files = sources.GetStaticMediaSources(video, false);
        var asked = files.Where(f => string.Equals(f.Id, sourceId, StringComparison.OrdinalIgnoreCase)).ToList();
        return (asked.Count > 0 ? asked : files).Select(Read).DefaultIfEmpty().ToList();

        static Film? Read(MediaSourceInfo file)
        {
            var picture = file.MediaStreams?.FirstOrDefault(s => s.Type == MediaStreamType.Video);
            return picture is null ? null : new Film(picture.BitRate ?? file.Bitrate ?? 0, file.Bitrate ?? 0, picture.VideoRange == VideoRange.HDR);
        }
    }
}
