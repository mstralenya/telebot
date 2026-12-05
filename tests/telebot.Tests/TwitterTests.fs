module Telebot.Tests.TwitterTests

open System.Text.Json
open Xunit
open Telebot.TwitterData
open Telebot.Twitter.Twitter
open Telebot.Replies

let private qrt =
    {
        allSameType = true
        combinedMediaUrl = None
        communityNote = None
        conversationID = "1"
        date = "2026-01-01"
        date_epoch = 0L
        hasMedia = false
        mediaURLs = []
        media_extended = []
        qrtURL = "https://x.com/q/status/2"
        text = Some "quoted text"
        tweetID = "2"
        tweetURL = "https://x.com/q/status/2"
        user_name = "Quoted User"
        user_profile_image_url = ""
        user_screen_name = "quoteduser"
        translation = None
    }

[<Fact>]
let ``renderTweet formats simple tweet`` () =
    let result = renderTweet "alice" "Alice" (Some "hello world") None None
    Assert.StartsWith("<b>Alice</b>", result)
    Assert.Contains("<blockquote>hello world</blockquote>", result)

[<Fact>]
let ``renderTweet formats tweet with quote`` () =
    let result = renderTweet "alice" "Alice" (Some "main\ntext") (Some qrt) (Some "quoted\ntext")
    Assert.Contains("Quoting <b>Quoted User</b>", result)
    Assert.Contains("<blockquote>main\ntext</blockquote>", result)
    Assert.Contains("<blockquote>quoted\ntext</blockquote>", result)

[<Fact>]
let ``renderTweet preserves attribution for a media-only quote`` () =
    let result = renderTweet "alice" "Alice" (Some "main") (Some qrt) None
    Assert.Contains("Quoting <b>Quoted User</b>", result)
    Assert.Contains("<blockquote>main</blockquote>", result)

[<Fact>]
let ``renderTweet with no body shows author only`` () =
    // The source uses "@<zero-width-space><name>"; reproduce exactly
    let zwsp = string (char 0x200B)
    let result = renderTweet "alice" "Alice" None None None
    Assert.Equal($"<b>Alice</b> <i>(@{zwsp}alice)</i>:", result)

[<Fact>]
let ``renderTweet original matches translated shape for same content`` () =
    // The "original" rendering path uses the same formatter; verify both calls agree
    let a = renderTweet "bob" "Bob" (Some "t") (Some qrt) (qrt.text)
    let b = renderTweet "bob" "Bob" (Some "t") (Some qrt) (Some "quoted text")
    Assert.Equal(b, a)

[<Fact>]
let ``FxTwitter quoted tweet accepts object-valued community note`` () =
    let json = """{
      "code": 200,
      "message": "OK",
      "tweet": {
        "id": "main",
        "url": "https://x.com/user/status/main",
        "text": "main text",
        "author": { "name": "Main", "screen_name": "main", "avatar_url": null },
        "media": null,
        "translation": null,
        "community_note": null,
        "created_at": null,
        "created_timestamp": 1,
        "quote": {
          "id": "quoted",
          "url": "https://x.com/user/status/quoted",
          "text": "quoted text",
          "author": { "name": "Quoted", "screen_name": "quoted", "avatar_url": null },
          "media": null,
          "translation": null,
          "community_note": { "text": "Context for this post", "entities": [] },
          "created_at": null,
          "created_timestamp": 2,
          "quote": null
        }
      }
    }"""

    let response = JsonSerializer.Deserialize<FxTweetResponse>(json)
    let tweet = FxConverter.toTweet response.tweet

    Assert.Equal(Some "Context for this post", tweet.qrt |> Option.bind _.communityNote)

[<Fact>]
let ``Twitter extractor accepts links without a scheme`` () =
    let url = "x.com/venturetwins/status/2106788740563873837"
    Assert.Equal<string list>([ url ], getLinks twitterRegex (Some url))
    Assert.Equal("https://x.com/venturetwins/status/2106788740563873837", normalizeTwitterUrl url)

[<Fact>]
let ``Twitter translation language is inserted before query parameters`` () =
    let url = "https://x.com/jimbo4xl/status/2107870845532258634?s=46&t=tracking"
    let result = buildTwitterApiUrl "https://api.fxtwitter.com/" (Some "ru") url
    Assert.Equal("https://api.fxtwitter.com/jimbo4xl/status/2107870845532258634/ru?s=46&t=tracking", result)

[<Fact>]
let ``Twitter API URL is unchanged by translation handling when language is disabled`` () =
    let url = "https://twitter.com/user/status/123?ref=test"
    let result = buildTwitterApiUrl "https://api.fxtwitter.com" None url
    Assert.Equal("https://api.fxtwitter.com/user/status/123?ref=test", result)

[<Theory>]
[<InlineData("https://www.x.com/user/status/123", "https://api.fxtwitter.com/user/status/123")>]
[<InlineData("http://twitter.com/user/status/123", "https://api.fxtwitter.com/user/status/123")>]
[<InlineData("https://www.twitter.com/user/status/123?s=20", "https://api.fxtwitter.com/user/status/123?s=20")>]
[<InlineData("https://X.COM/user/status/123", "https://api.fxtwitter.com/user/status/123")>]
[<InlineData("www.x.com/user/status/123", "https://api.fxtwitter.com/user/status/123")>]
let ``Twitter API URL rewrites www, http, and uppercase hosts to FxTwitter`` (input: string, expected: string) =
    let result = buildTwitterApiUrl "https://api.fxtwitter.com/" None input
    Assert.Equal(expected, result)

let private media kind url : TwitterMediaExtended =
    { altText = None; size = { width = 640; height = 480 }; thumbnail_url = ""; mediaType = kind; url = url }

[<Fact>]
let ``rich tweet with single main and quoted photos uses standalone blocks`` () =
    let tweet : Tweet =
        { date_epoch = 0L; mediaURLs = []; media_extended = [media TwitterMedia.Image "https://cdn.example/main.jpg"]
          qrt = Some { qrt with media_extended = [{ media TwitterMedia.Image "https://cdn.example/quote.jpg" with size = {width = 1770; height = 883} }] }
          qrtURL = ""; text = None; tweetID = "1"; tweetURL = ""; user_name = "A < B & C"
          user_profile_image_url = ""; user_screen_name = "alice"; translation = None }
    let html = renderRichTweet tweet (Some "main\r\ntext\n\nnext paragraph") (Some "<i>【TL EN→RU】</i>\nquoted\ntext")
    Assert.Contains("A &lt; B &amp; C", html)
    Assert.Contains("<blockquote>main<br>text<br><br>next paragraph</blockquote>", html)
    Assert.Contains("<blockquote><i>【TL EN→RU】</i><br>quoted<br>text</blockquote>", html)
    Assert.Contains("<img src=\"https://cdn.example/main.jpg\"/>Quoting", html)
    Assert.EndsWith("<img src=\"https://cdn.example/quote.jpg\"/>", html)
    Assert.DoesNotContain("tg-collage", html)

[<Fact>]
let ``rich media keeps mixed photos and video together in a multi-item collage`` () =
    let html = renderMedia [media TwitterMedia.Image "https://cdn.example/photo.jpg"; media TwitterMedia.Video "https://cdn.example/video.mp4"]
    Assert.Equal("<tg-collage><img src=\"https://cdn.example/photo.jpg\"/><video src=\"https://cdn.example/video.mp4\"/></tg-collage>", html)

[<Fact>]
let ``rich media uses a standalone video for one item`` () =
    let html = renderMedia [media TwitterMedia.Video "https://cdn.example/video.mp4"]
    Assert.Equal("<video src=\"https://cdn.example/video.mp4\"/>", html)

[<Fact>]
let ``filtering an invalid source cannot leave a single-item collage`` () =
    let html = renderMedia [media TwitterMedia.Image "https://cdn.example/photo.jpg"; media TwitterMedia.Image "javascript:alert(1)"]
    Assert.Equal("<img src=\"https://cdn.example/photo.jpg\"/>", html)

[<Fact>]
let ``empty rich media does not emit an empty collage`` () =
    Assert.Equal("", renderMedia [])
    Assert.Equal("", renderMedia [media TwitterMedia.Image "javascript:alert(1)"])

[<Fact>]
let ``rich media escapes URL attributes and rejects non-http sources`` () =
    let html = renderMedia [media TwitterMedia.Image "https://cdn.example/a.jpg?a=1&b=2"; media TwitterMedia.Image "javascript:alert(1)"]
    Assert.Contains("a=1&amp;b=2", html)
    Assert.DoesNotContain("javascript:", html)

let private fxTweet text translation quote : FxTweet =
    { id = "test"; url = "https://x.com/test/status/1"; text = Some text
      author = { name = "Test"; screen_name = "test"; avatar_url = None }
      media = None; translation = translation; community_note = None
      created_at = None; created_timestamp = 0L; quote = quote }

[<Theory>]
[<InlineData("You're using an older version of DeepL. To continue using the app, please update to the latest version.")>]
[<InlineData("You’re using an older version of DeepL.\n\nВы используете старую версию DeepL.")>]
[<InlineData("You&#39;re using an older version of DeepL.")>]
[<InlineData("DeepL: quota exceeded")>]
[<InlineData("[DeepL] Error: Too many requests")>]
[<InlineData("")>]
[<InlineData("   ")>]
[<InlineData(null)>]
let ``FxTwitter provider errors fall back to the original tweet`` (error: string) =
    let translation = { text = error; source_lang = "en"; target_lang = "ru" }
    let tweet = FxConverter.toTweet (fxTweet "Here are your six nominees for Game of the Year." (Some translation) None)
    Assert.Equal(None, tweet.translation)
    Assert.Equal(Some "Here are your six nominees for Game of the Year.", tweet.text)

[<Fact>]
let ``bad quoted translation does not discard a valid main translation`` () =
    let valid = { text = "Правильный перевод"; source_lang = "en"; target_lang = "ru" }
    let invalid = { valid with text = "You're using an older version of DeepL." }
    let quote = fxTweet "Quoted original" (Some invalid) None
    let tweet = FxConverter.toTweet (fxTweet "Main original" (Some valid) (Some quote))
    Assert.Equal(Some valid.text, tweet.translation |> Option.map _.text)
    Assert.Equal(None, tweet.qrt |> Option.bind _.translation)
    Assert.Equal(Some "Quoted original", tweet.qrt |> Option.bind _.text)

[<Fact>]
let ``legitimate tweet quoting a provider warning is not rejected`` () =
    let original = "DeepL says: You're using an older version of DeepL. What changed?"
    Assert.True(FxConverter.isUsableTranslation (Some original) original)
    Assert.True(FxConverter.isUsableTranslation (Some "I use DeepL daily") "Я ежедневно использую DeepL")
