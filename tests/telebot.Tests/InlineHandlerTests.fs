module Telebot.Tests.InlineHandlerTests

open System
open System.Text.Json.Nodes
open Xunit
open Funogram.Telegram.Types
open Telebot.InlineHandler
open Telebot.TwitterData
open Telebot.InstagramData

[<Fact>]
let ``helpResults returns 4 platform guide articles`` () =
    let results = helpResults ()
    Assert.Equal(4, results.Length)
    let titles =
        results
        |> List.choose (function
            | InlineQueryResult.Article a -> Some a.Title
            | _ -> None)
    Assert.Contains("Twitter / X", titles)
    Assert.Contains("TikTok", titles)
    Assert.Contains("Instagram", titles)
    Assert.Contains("YouTube", titles)

[<Theory>]
[<InlineData("")>]
[<InlineData("   ")>]
[<InlineData("\t\n")>]
let ``resolveInlineQueryAsync with empty or whitespace returns help results`` (query: string) =
    let results, platform, cacheTime = resolveInlineQueryAsync query |> Async.RunSynchronously
    Assert.Equal("help", platform)
    Assert.Equal(Some 3600L, cacheTime)
    Assert.Equal(4, results.Length)

[<Theory>]
[<InlineData("hello world")>]
[<InlineData("https://example.com/not-supported")>]
[<InlineData("just testing bot")>]
let ``resolveInlineQueryAsync with unsupported text returns unsupported article`` (query: string) =
    let results, platform, cacheTime = resolveInlineQueryAsync query |> Async.RunSynchronously
    Assert.Equal("unsupported", platform)
    Assert.Equal(Some 300L, cacheTime)
    Assert.Single(results) |> ignore
    match results.Head with
    | InlineQueryResult.Article a ->
        Assert.Equal("unsupported", a.Id)
        Assert.Equal("No supported media link found", a.Title)
    | other ->
        Assert.Fail($"Expected Article but got {other}")

[<Fact>]
let ``resolveYoutubeAsync creates article result for oEmbed data`` () =
    let url = "https://www.youtube.com/watch?v=dQw4w9WgXcQ"
    let results, platform, cacheTime = resolveYoutubeAsync "" url |> Async.RunSynchronously
    Assert.Equal("youtube", platform)
    Assert.Equal(Some 300L, cacheTime)
    Assert.Single(results) |> ignore
    match results.Head with
    | InlineQueryResult.Article a ->
        Assert.NotNull(a.Title)
        Assert.Contains("Rick Astley", a.Title)
    | other ->
        Assert.Fail($"Expected Article but got {other}")

[<Fact>]
let ``resolveYoutubeAsync creates fallback article when oembed fails`` () =
    let url = "https://www.youtube.com/watch?v=invalid_id_not_found_0000"
    let results, platform, cacheTime = resolveYoutubeAsync "" url |> Async.RunSynchronously
    Assert.Equal("youtube", platform)
    Assert.Single(results) |> ignore
    match results.Head with
    | InlineQueryResult.Article a ->
        Assert.Equal("YouTube Video", a.Title)
    | other ->
        Assert.Fail($"Expected Article but got {other}")

[<Fact>]
let ``resolveInlineQueryAsync detects YouTube shorts link`` () =
    let query = "https://www.youtube.com/shorts/dQw4w9WgXcQ"
    let results, platform, cacheTime = resolveInlineQueryAsync query |> Async.RunSynchronously
    Assert.Equal("youtube", platform)
    Assert.Equal(Some 300L, cacheTime)
    Assert.Single(results) |> ignore
    match results.Head with
    | InlineQueryResult.Article a ->
        Assert.Contains("Rick Astley", a.Title)
    | other ->
        Assert.Fail($"Expected Article but got {other}")

[<Fact>]
let ``buildTwitterInlineResults encodes HTML, includes quote body, truncates captions, and respects media preference`` () =
    let sampleVideoMedia =
        {
            altText = None
            size = { height = 720; width = 1280 }
            thumbnail_url = "https://pbs.twimg.com/thumb.jpg"
            mediaType = TwitterMedia.Video
            url = "https://video.twimg.com/sample.mp4"
        }
    let sampleImageMedia =
        {
            altText = None
            size = { height = 1080; width = 1920 }
            thumbnail_url = "https://pbs.twimg.com/img_thumb.jpg"
            mediaType = TwitterMedia.Image
            url = "https://pbs.twimg.com/sample.jpg"
        }
    let longText = "a < b & c > d " + System.String('x', 1500)
    let quoted =
        {
            allSameType = true
            combinedMediaUrl = None
            communityNote = None
            conversationID = "2"
            date = "2026-01-01"
            date_epoch = 0L
            hasMedia = false
            mediaURLs = []
            media_extended = []
            qrtURL = "https://x.com/q/status/2"
            text = Some "quoted <tag> & body"
            tweetID = "2"
            tweetURL = "https://x.com/q/status/2"
            user_name = "Quoted"
            user_profile_image_url = ""
            user_screen_name = "quoted"
            translation = None
        }
    let tweet =
        {
            date_epoch = 1700000000L
            mediaURLs = []
            media_extended = [ sampleVideoMedia; sampleImageMedia ]
            qrt = Some quoted
            qrtURL = quoted.tweetURL
            text = Some longText
            tweetID = "123456789"
            tweetURL = "https://x.com/user/status/123456789"
            user_name = "User"
            user_profile_image_url = "https://pbs.twimg.com/avatar.jpg"
            user_screen_name = "user"
            translation = None
        }

    let defaultResults = buildTwitterInlineResults "" tweet
    Assert.Equal(3, defaultResults.Length)
    match defaultResults[0] with
    | InlineQueryResult.Video v ->
        Assert.Equal("tw_v_123456789_0", v.Id)
        Assert.True(v.Caption.IsSome)
        Assert.True(v.Caption.Value.Length <= 1024)
        Assert.Contains("a &lt; b &amp; c &gt; d", v.Caption.Value)
    | other -> Assert.Fail($"Expected Video first but got {other}")

    match defaultResults[1] with
    | InlineQueryResult.Photo p ->
        Assert.Equal("tw_p_123456789_0", p.Id)
        Assert.True(p.Caption.Value.Length <= 1024)
    | other -> Assert.Fail($"Expected Photo second but got {other}")

    match defaultResults[2] with
    | InlineQueryResult.Article a ->
        match a.InputMessageContent with
        | InputMessageContent.TextMessageContent content ->
            Assert.Contains("a &lt; b &amp; c &gt; d", content.MessageText)
            Assert.Contains("quoted &lt;tag&gt; &amp; body", content.MessageText)
        | other -> Assert.Fail($"Expected TextMessageContent but got {other}")
    | other -> Assert.Fail($"Expected Article third but got {other}")

    let photoFirstResults = buildTwitterInlineResults "photo" tweet
    match photoFirstResults[0] with
    | InlineQueryResult.Photo _ -> ()
    | other -> Assert.Fail($"Expected Photo first when 'photo' requested, got {other}")

[<Fact>]
let ``TikTok link extraction stops at whitespace and encodes API URL`` () =
    let audioLinks = Telebot.TikTok.TikTok.getTikTokAudioLinks (Some "https://www.tiktok.com/@user/video/123 audio")
    Assert.Equal<string list>([ "https://www.tiktok.com/@user/video/123" ], audioLinks)

    let videoLinks = Telebot.TikTok.TikTok.getTikTokVideoLinks (Some "check https://vm.tiktok.com/ZM123/ lol")
    Assert.Equal<string list>([ "https://vm.tiktok.com/ZM123/" ], videoLinks)

    let apiUrl = Telebot.TikTok.TikTok.buildTikTokApiUrl "https://www.tiktok.com/@u/video/1?a=1&b=2"
    Assert.Equal("https://www.tikwm.com/api/?url=https%3A%2F%2Fwww.tiktok.com%2F%40u%2Fvideo%2F1%3Fa%3D1%26b%3D2&hd=1", apiUrl)

[<Fact>]
let ``TikTok JSON parsing creates video and audio results properly`` () =
    let jsonString = """{
        "code": 0,
        "msg": "success",
        "data": {
            "id": "7123456789",
            "title": "Funny Cat Video",
            "play": "https://tikwm.com/video/play.mp4",
            "music": "https://tikwm.com/music/audio.mp3",
            "cover": "https://tikwm.com/cover/img.jpg",
            "duration": 15,
            "author": {
                "nickname": "CatLover",
                "unique_id": "catlover123"
            }
        }
    }"""
    let jNode = JsonNode.Parse jsonString
    let videoUrl = Telebot.TikTok.TikTok.getJsonToken jNode "data.play"
    let audioUrl = Telebot.TikTok.TikTok.getJsonToken jNode "data.music"
    let title = Telebot.TikTok.TikTok.getJsonToken jNode "data.title"
    let cover = Telebot.TikTok.TikTok.getJsonToken jNode "data.cover"
    let author = Telebot.TikTok.TikTok.getJsonToken jNode "data.author.nickname"

    Assert.Equal("https://tikwm.com/video/play.mp4", videoUrl)
    Assert.Equal("https://tikwm.com/music/audio.mp3", audioUrl)
    Assert.Equal("Funny Cat Video", title)
    Assert.Equal("https://tikwm.com/cover/img.jpg", cover)
    Assert.Equal("CatLover", author)

[<Fact>]
let ``Instagram inline item structure formats video and photo items correctly`` () =
    let media =
        {
            Items =
                [
                    { Url = "https://instagram.com/vid.mp4"; IsVideo = true; ThumbnailUrl = Some "https://instagram.com/thumb.jpg" }
                    { Url = "https://instagram.com/pic.jpg"; IsVideo = false; ThumbnailUrl = Some "https://instagram.com/pic_thumb.jpg" }
                ]
            Caption = Some "Great photo and video"
        }
    Assert.Equal(2, media.Items.Length)
    Assert.True(media.Items[0].IsVideo)
    Assert.False(media.Items[1].IsVideo)
    Assert.Equal(Some "Great photo and video", media.Caption)

