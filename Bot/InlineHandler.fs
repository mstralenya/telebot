module Telebot.InlineHandler

open System
open System.Net
open Funogram.Api
open Funogram.Telegram
open Funogram.Telegram.Bot
open Funogram.Telegram.Types
open Serilog
open Telebot.Blacklist
open Telebot.PrometheusMetrics
open Telebot.Replies
open Telebot.TwitterData
open Telebot.InstagramData
open Telebot.Twitter
open Telebot.TikTok
open Telebot.Instagram
open Telebot.Youtube

let helpResults () : InlineQueryResult list =
    [
        InlineQueryResultArticle.Create(
            "article",
            "help_tw",
            "Twitter / X",
            InputMessageContent.TextMessageContent(InputTextMessageContent.Create("Paste a Twitter/X post link (https://x.com/...) to share video, photos, or text.")),
            description = "Share tweets, videos, and photos inline"
        )
        |> InlineQueryResult.Article

        InlineQueryResultArticle.Create(
            "article",
            "help_tt",
            "TikTok",
            InputMessageContent.TextMessageContent(InputTextMessageContent.Create("Paste a TikTok link (https://www.tiktok.com/...) to share videos or audio.")),
            description = "Share TikTok videos or audio inline"
        )
        |> InlineQueryResult.Article

        InlineQueryResultArticle.Create(
            "article",
            "help_ig",
            "Instagram",
            InputMessageContent.TextMessageContent(InputTextMessageContent.Create("Paste an Instagram link (https://www.instagram.com/...) to share reels or posts.")),
            description = "Share reels and photo posts inline"
        )
        |> InlineQueryResult.Article

        InlineQueryResultArticle.Create(
            "article",
            "help_yt",
            "YouTube",
            InputMessageContent.TextMessageContent(InputTextMessageContent.Create("Paste a YouTube link (https://youtu.be/...) to share preview inline.")),
            description = "Share YouTube video previews inline"
        )
        |> InlineQueryResult.Article
    ]

let internal buildTwitterInlineResults (query: string) (tweet: Tweet) : InlineQueryResult list =
    let isVideoRequested = query.IndexOf("video", StringComparison.OrdinalIgnoreCase) >= 0
    let isPhotoRequested = query.IndexOf("photo", StringComparison.OrdinalIgnoreCase) >= 0 || query.IndexOf("image", StringComparison.OrdinalIgnoreCase) >= 0

    let encodedText = tweet.text |> Option.map WebUtility.HtmlEncode
    let encodedQrtText = tweet.qrt |> Option.bind _.text |> Option.map WebUtility.HtmlEncode
    let caption = truncateWithEllipsis encodedText 1024

    let videoItems =
        tweet.media_extended
        |> List.filter (fun m -> m.mediaType = TwitterMedia.Video)
        |> List.mapi (fun i m ->
            InlineQueryResultVideo.Create(
                "video",
                $"tw_v_{tweet.tweetID}_{i}",
                m.url,
                "video/mp4",
                m.thumbnail_url,
                $"{tweet.user_name} (@{tweet.user_screen_name})",
                ?caption = caption,
                parseMode = ParseMode.HTML,
                videoWidth = int64 m.size.width,
                videoHeight = int64 m.size.height
            )
            |> InlineQueryResult.Video
        )

    let photoItems =
        tweet.media_extended
        |> List.filter (fun m -> m.mediaType = TwitterMedia.Image)
        |> List.mapi (fun i m ->
            InlineQueryResultPhoto.Create(
                "photo",
                $"tw_p_{tweet.tweetID}_{i}",
                m.url,
                m.thumbnail_url,
                title = $"{tweet.user_name} (@{tweet.user_screen_name})",
                ?caption = caption,
                parseMode = ParseMode.HTML,
                photoWidth = int64 m.size.width,
                photoHeight = int64 m.size.height
            )
            |> InlineQueryResult.Photo
        )

    let renderedHtml =
        Twitter.renderTweet tweet.user_screen_name tweet.user_name encodedText tweet.qrt encodedQrtText
        |> Some
        |> fun s -> truncateWithEllipsis s 4096
        |> Option.defaultValue ""

    let article =
        InlineQueryResultArticle.Create(
            "article",
            $"tw_art_{tweet.tweetID}",
            $"{tweet.user_name} (@{tweet.user_screen_name})",
            InputMessageContent.TextMessageContent(InputTextMessageContent.Create(renderedHtml, parseMode = ParseMode.HTML)),
            ?description = tweet.text,
            ?thumbnailUrl = (if not (String.IsNullOrEmpty tweet.user_profile_image_url) then Some tweet.user_profile_image_url else None)
        )
        |> InlineQueryResult.Article

    if isVideoRequested then
        videoItems @ photoItems @ [article]
    elif isPhotoRequested then
        photoItems @ videoItems @ [article]
    else
        videoItems @ photoItems @ [article]

let internal resolveTwitterAsync (query: string) (url: string) : Async<InlineQueryResult list * string * int64 option> =
    async {
        match! Twitter.getTweetFromUrlAsync url with
        | Some tweet ->
            return buildTwitterInlineResults query tweet, "twitter", Some 300L
        | None ->
            let fallback =
                InlineQueryResultArticle.Create(
                    "article",
                    $"tw_fallback_{Guid.NewGuid()}",
                    "Twitter / X Post",
                    InputMessageContent.TextMessageContent(InputTextMessageContent.Create(url)),
                    description = url
                )
                |> InlineQueryResult.Article
            return [fallback], "twitter", Some 30L
    }

let internal resolveTikTokAsync (query: string) (url: string) : Async<InlineQueryResult list * string * int64 option> =
    async {
        let isAudioRequested =
            query.IndexOf("audio", StringComparison.OrdinalIgnoreCase) >= 0 ||
            query.IndexOf("mp3", StringComparison.OrdinalIgnoreCase) >= 0 ||
            query.IndexOf("music", StringComparison.OrdinalIgnoreCase) >= 0

        match! TikTok.fetchTikTokUrl url with
        | Some jObject ->
            let videoUrl = TikTok.getJsonToken jObject "data.play"
            let audioUrl = TikTok.getJsonToken jObject "data.music"
            let title = TikTok.getJsonToken jObject "data.title"
            let cover =
                let c = TikTok.getJsonToken jObject "data.cover"
                if String.IsNullOrWhiteSpace c then TikTok.getJsonToken jObject "data.origin_cover" else c
            let author = TikTok.getJsonToken jObject "data.author.nickname"
            let duration =
                match Int64.TryParse(TikTok.getJsonToken jObject "data.duration") with
                | true, d -> Some d
                | _ -> None

            let vidTitle = if not (String.IsNullOrWhiteSpace title) then title else "TikTok Video"
            let caption =
                let authorStr = if not (String.IsNullOrWhiteSpace author) then $"<b>{WebUtility.HtmlEncode author}</b>: " else ""
                let titleStr = if not (String.IsNullOrWhiteSpace title) then WebUtility.HtmlEncode title else ""
                if String.IsNullOrWhiteSpace(authorStr + titleStr) then None
                else truncateWithEllipsis (Some $"{authorStr}{titleStr}") 1024

            let thumb = if not (String.IsNullOrWhiteSpace cover) then cover else videoUrl

            let videoOpt =
                if not (String.IsNullOrWhiteSpace videoUrl) then
                    InlineQueryResultVideo.Create(
                        "video",
                        $"tt_v_{Guid.NewGuid()}",
                        videoUrl,
                        "video/mp4",
                        thumb,
                        vidTitle,
                        ?caption = caption,
                        parseMode = ParseMode.HTML,
                        ?description = (if not (String.IsNullOrWhiteSpace author) then Some author else None),
                        ?videoDuration = duration
                    )
                    |> InlineQueryResult.Video
                    |> Some
                else None

            let audioOpt =
                if not (String.IsNullOrWhiteSpace audioUrl) then
                    InlineQueryResultAudio.Create(
                        "audio",
                        $"tt_a_{Guid.NewGuid()}",
                        audioUrl,
                        (if not (String.IsNullOrWhiteSpace title) then $"{title} (Audio)" else "TikTok Audio"),
                        ?performer = (if not (String.IsNullOrWhiteSpace author) then Some author else None)
                    )
                    |> InlineQueryResult.Audio
                    |> Some
                else None

            let article =
                let msgText =
                    let authorStr = if not (String.IsNullOrWhiteSpace author) then $"<b>{WebUtility.HtmlEncode author}</b>\n" else ""
                    let titleStr = if not (String.IsNullOrWhiteSpace title) then $"{WebUtility.HtmlEncode title}\n" else ""
                    $"{authorStr}{titleStr}{WebUtility.HtmlEncode url}"
                InlineQueryResultArticle.Create(
                    "article",
                    $"tt_art_{Guid.NewGuid()}",
                    vidTitle,
                    InputMessageContent.TextMessageContent(InputTextMessageContent.Create(msgText, parseMode = ParseMode.HTML)),
                    ?description = (if not (String.IsNullOrWhiteSpace author) then Some author else None),
                    ?thumbnailUrl = (if not (String.IsNullOrWhiteSpace thumb) then Some thumb else None)
                )
                |> InlineQueryResult.Article

            let results =
                if isAudioRequested then
                    [ audioOpt; videoOpt; Some article ] |> List.choose id
                else
                    [ videoOpt; audioOpt; Some article ] |> List.choose id

            return results, "tiktok", Some 300L
        | None ->
            let fallback =
                InlineQueryResultArticle.Create(
                    "article",
                    $"tt_fallback_{Guid.NewGuid()}",
                    "TikTok Link",
                    InputMessageContent.TextMessageContent(InputTextMessageContent.Create(url)),
                    description = url
                )
                |> InlineQueryResult.Article
            return [fallback], "tiktok", Some 30L
    }

let internal resolveInstagramAsync (_query: string) (url: string) : Async<InlineQueryResult list * string * int64 option> =
    async {
        match! Instagram.getInstagramInlineMediaAsync url with
        | Some media ->
            let encodedCaption = media.Caption |> Option.map WebUtility.HtmlEncode
            let truncatedCaption = truncateWithEllipsis encodedCaption 1024
            let mediaResults =
                media.Items
                |> List.mapi (fun i item ->
                    let thumb = item.ThumbnailUrl |> Option.defaultValue item.Url
                    if item.IsVideo then
                        InlineQueryResultVideo.Create(
                            "video",
                            $"ig_v_{i}_{Guid.NewGuid()}",
                            item.Url,
                            "video/mp4",
                            thumb,
                            "Instagram Video",
                            ?caption = truncatedCaption,
                            parseMode = ParseMode.HTML
                        )
                        |> InlineQueryResult.Video
                    else
                        InlineQueryResultPhoto.Create(
                            "photo",
                            $"ig_p_{i}_{Guid.NewGuid()}",
                            item.Url,
                            thumb,
                            title = "Instagram Photo",
                            ?caption = truncatedCaption,
                            parseMode = ParseMode.HTML
                        )
                        |> InlineQueryResult.Photo
                )

            let article =
                let msg =
                    match media.Caption with
                    | Some c when not (String.IsNullOrWhiteSpace c) -> $"{WebUtility.HtmlEncode c}\n{WebUtility.HtmlEncode url}"
                    | _ -> WebUtility.HtmlEncode url
                let truncatedMsg = truncateWithEllipsis (Some msg) 4096 |> Option.defaultValue (WebUtility.HtmlEncode url)
                InlineQueryResultArticle.Create(
                    "article",
                    $"ig_art_{Guid.NewGuid()}",
                    "Instagram Post",
                    InputMessageContent.TextMessageContent(InputTextMessageContent.Create(truncatedMsg, parseMode = ParseMode.HTML)),
                    ?description = media.Caption,
                    ?thumbnailUrl = (media.Items |> List.tryHead |> Option.bind _.ThumbnailUrl)
                )
                |> InlineQueryResult.Article

            return mediaResults @ [article], "instagram", Some 300L
        | None ->
            let fallback =
                InlineQueryResultArticle.Create(
                    "article",
                    $"ig_fallback_{Guid.NewGuid()}",
                    "Instagram Link",
                    InputMessageContent.TextMessageContent(InputTextMessageContent.Create(url)),
                    description = url
                )
                |> InlineQueryResult.Article
            return [fallback], "instagram", Some 30L
    }

let internal resolveYoutubeAsync (_query: string) (url: string) : Async<InlineQueryResult list * string * int64 option> =
    async {
        match! Youtube.fetchYoutubeOEmbedAsync url with
        | Some oembed ->
            let text = $"<b>{WebUtility.HtmlEncode oembed.Title}</b>\n<i>Channel: {WebUtility.HtmlEncode oembed.AuthorName}</i>\n{WebUtility.HtmlEncode url}"
            let article =
                InlineQueryResultArticle.Create(
                    "article",
                    $"yt_{Guid.NewGuid()}",
                    oembed.Title,
                    InputMessageContent.TextMessageContent(InputTextMessageContent.Create(text, parseMode = ParseMode.HTML)),
                    description = $"{oembed.AuthorName} • YouTube",
                    thumbnailUrl = oembed.ThumbnailUrl
                )
                |> InlineQueryResult.Article
            return [article], "youtube", Some 300L
        | None ->
            let fallback =
                InlineQueryResultArticle.Create(
                    "article",
                    $"yt_fallback_{Guid.NewGuid()}",
                    "YouTube Video",
                    InputMessageContent.TextMessageContent(InputTextMessageContent.Create(url)),
                    description = url
                )
                |> InlineQueryResult.Article
            return [fallback], "youtube", Some 30L
    }

let resolveInlineQueryAsync (query: string) : Async<InlineQueryResult list * string * int64 option> =
    async {
        if String.IsNullOrWhiteSpace query then
            return helpResults (), "help", Some 3600L
        else
            let twLinks = getLinks Twitter.twitterRegex (Some query)
            let ttLinks = getLinks TikTok.tikTokRegex (Some query)
            let igLinks =
                getLinks Instagram.postRegex (Some query)
                @ getLinks Instagram.shareRegex (Some query)
                @ getLinks Instagram.storyRegex (Some query)
            let ytLinks = getLinks Youtube.youtubeRegex (Some query)

            if not (List.isEmpty twLinks) then
                return! resolveTwitterAsync query (List.head twLinks)
            elif not (List.isEmpty ttLinks) then
                return! resolveTikTokAsync query (List.head ttLinks)
            elif not (List.isEmpty igLinks) then
                return! resolveInstagramAsync query (List.head igLinks)
            elif not (List.isEmpty ytLinks) then
                return! resolveYoutubeAsync query (List.head ytLinks)
            else
                let unsupported =
                    InlineQueryResultArticle.Create(
                        "article",
                        "unsupported",
                        "No supported media link found",
                        InputMessageContent.TextMessageContent(InputTextMessageContent.Create("Please paste a link from Twitter/X, TikTok, Instagram, or YouTube to share media.")),
                        description = "Supported platforms: Twitter/X, TikTok, Instagram, YouTube"
                    )
                    |> InlineQueryResult.Article
                return [unsupported], "unsupported", Some 300L
    }

let answerInlineQueryAsync (ctx: UpdateContext) (iq: InlineQuery) (results: InlineQueryResult list) (cacheTime: int64 option) (isPersonal: bool option) : Async<unit> =
    async {
        let req =
            Req.AnswerInlineQuery.Make(
                inlineQueryId = iq.Id,
                results = (results |> List.toArray),
                ?cacheTime = cacheTime,
                ?isPersonal = isPersonal
            )
        let! res = req |> api ctx.Config
        match res with
        | Ok _ ->
            Log.Debug("Successfully answered inline query {QueryId}", iq.Id)
        | Error err ->
            Log.Error("Failed to answer inline query {QueryId}: {Code} - {Description}", iq.Id, err.ErrorCode, err.Description)
    }

let handleInlineQueryAsync (ctx: UpdateContext) (iq: InlineQuery) : Async<unit> =
    async {
        try
            let query = (defaultArg (Option.ofObj iq.Query) "").Trim()
            let user = iq.From
            let userId = user.Id

            if isBlacklisted userId (Some userId) then
                Log.Information("Inline query ignored due to blacklist. UserId: {UserId}", userId)
                inlineQueriesCounter.WithLabels([|"blacklist"; "ignored"|]).Inc()
                do! answerInlineQueryAsync ctx iq [] (Some 3600L) (Some true)
            else
                Log.Information("Received inline query from user {UserId}: '{Query}'", userId, query)
                let! results, platform, cacheTime = resolveInlineQueryAsync query
                inlineQueriesCounter.WithLabels([|platform; "success"|]).Inc()
                do! answerInlineQueryAsync ctx iq results cacheTime (Some false)
                Log.Information("Answered inline query {QueryId} for user {UserId} with {Count} results ({Platform})", iq.Id, userId, results.Length, platform)
        with ex ->
            Log.Error(ex, "Error processing inline query {QueryId}", iq.Id)
            inlineQueriesCounter.WithLabels([|"error"; "failure"|]).Inc()
            try
                do! answerInlineQueryAsync ctx iq [] (Some 5L) (Some false)
            with _ -> ()
    }

let handleChosenInlineResultAsync (_ctx: UpdateContext) (cir: ChosenInlineResult) : Async<unit> =
    async {
        try
            Log.Information("Chosen inline result {ResultId} selected by user {UserId} for query '{Query}'", cir.ResultId, cir.From.Id, cir.Query)
            chosenInlineResultsCounter.Inc()
        with ex ->
            Log.Error(ex, "Error handling chosen inline result")
    }
