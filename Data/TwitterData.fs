module Telebot.TwitterData

open System
open System.Net
open System.Text.Json
open System.Text.Json.Serialization
open System.Text.RegularExpressions
open Serilog

// Define the data structures
type TwitterSize = { height: int; width: int }

type TwitterMedia =
    | Image = 0
    | Video = 1

type TwitterMediaJsonConverter() =
    inherit JsonConverter<TwitterMedia>()

    let parseMediaType (mediaStr: string) =
        match mediaStr.ToLowerInvariant() with
        | "video"
        | "gif" -> TwitterMedia.Video
        | "image" -> TwitterMedia.Image
        | _ -> failwith $"Unknown media type: {mediaStr}"

    override _.Read(reader, _typeToConvert, options) =
        let mediaType = reader.GetString()
        parseMediaType mediaType

    override _.Write(writer, value, options) =
        match value with
        | TwitterMedia.Image -> writer.WriteStringValue "image"
        | TwitterMedia.Video -> writer.WriteStringValue "video"
        | _ -> System.ArgumentOutOfRangeException() |> raise

type TwitterMediaExtended =
    {
        altText: string option
        size: TwitterSize
        thumbnail_url: string
        [<JsonPropertyName("type")>]
        [<JsonConverter(typeof<TwitterMediaJsonConverter>)>]
        mediaType: TwitterMedia
        url: string
    }

type TwitterTranslation =
    {
        text: string
        source_language: string
        destination_language: string
    }

type TwitterQrt =
    {
        allSameType: bool
        combinedMediaUrl: string option
        communityNote: string option
        conversationID: string
        date: string
        date_epoch: int64
        hasMedia: bool
        mediaURLs: string list
        media_extended: TwitterMediaExtended list
        qrtURL: string
        text: string option
        tweetID: string
        tweetURL: string
        user_name: string
        user_profile_image_url: string
        user_screen_name: string
        translation: TwitterTranslation option
    }

type Tweet =
    {
        date_epoch: int64
        mediaURLs: string list
        media_extended: TwitterMediaExtended list
        qrt: TwitterQrt option
        qrtURL: string
        text: string option
        tweetID: string
        tweetURL: string
        user_name: string
        user_profile_image_url: string
        user_screen_name: string
        translation: TwitterTranslation option
    }

type FxTranslation =
    {
        text: string
        source_lang: string
        target_lang: string
    }

type FxAuthor =
    {
        name: string
        screen_name: string
        avatar_url: string option
    }

type FxMediaItem =
    {
        [<JsonPropertyName("type")>]
        mediaType: string
        url: string
        width: int
        height: int
        thumbnail_url: string option
        altText: string option
    }

type FxMedia =
    {
        all: FxMediaItem list option
    }

type FxTweet =
    {
        id: string
        url: string
        text: string option
        author: FxAuthor
        media: FxMedia option
        translation: FxTranslation option
        community_note: JsonElement option
        created_at: string option
        created_timestamp: int64
        quote: FxTweet option
    }

type FxTweetResponse =
    {
        code: int
        message: string
        tweet: FxTweet
    }

module FxConverter =
    let private providerErrorSignatures = [
        "you're using an older version of deepl."
        "you are using an older version of deepl."
        "вы используете старую версию deepl."
        "sie verwenden eine ältere version von deepl."
        "deepl quota exceeded"
        "deepl: quota exceeded"
        "deepl translation limit reached"
        "deepl: too many requests"
        "[deepl] error: too many requests"
    ]

    let private normalizeTranslationText (text: string) =
        if String.IsNullOrWhiteSpace text then ""
        else
            let decoded = WebUtility.HtmlDecode(text).Replace('\u2019', '\'')
            let plain = Regex.Replace(decoded, "<[^>]+>", " ")
            Regex.Replace(plain, @"\s+", " ").Trim().ToLowerInvariant()

    /// Provider failures can arrive as successful API responses, including in cached HTML.
    let internal isUsableTranslation (original: string option) (translated: string) =
        let candidate = normalizeTranslationText translated
        let source = original |> Option.map normalizeTranslationText |> Option.defaultValue ""
        candidate <> ""
        && not (providerErrorSignatures |> List.exists (fun signature ->
            candidate.Contains(signature, StringComparison.Ordinal)
            && not (source.Contains(signature, StringComparison.Ordinal))))

    let private communityNoteText (note: JsonElement option) =
        note
        |> Option.bind (fun value ->
            match value.ValueKind with
            | JsonValueKind.String -> value.GetString() |> Option.ofObj
            | JsonValueKind.Object ->
                match value.TryGetProperty("text") with
                | true, text when text.ValueKind = JsonValueKind.String -> text.GetString() |> Option.ofObj
                | _ -> None
            | _ -> None)

    let private mapMediaItem (item: FxMediaItem) : TwitterMediaExtended =
        let mediaType =
            match item.mediaType.ToLowerInvariant() with
            | "video"
            | "gif" -> TwitterMedia.Video
            | _ -> TwitterMedia.Image
        {
            altText = item.altText
            size = { height = item.height; width = item.width }
            thumbnail_url = defaultArg item.thumbnail_url item.url
            mediaType = mediaType
            url = item.url
        }

    let private allSameType (mediaList: TwitterMediaExtended list) =
        match mediaList with
        | [] -> true
        | first :: rest -> rest |> List.forall (fun item -> item.mediaType = first.mediaType)

    let private mapTranslation (tweetId: string) original (t: FxTranslation option) : TwitterTranslation option =
        match t with
        | Some tl when isUsableTranslation original tl.text ->
            Some {
                text = tl.text
                source_language = tl.source_lang
                destination_language = tl.target_lang
            }
        | Some _ ->
            Log.Warning("Discarded invalid FxTwitter translation for tweet {TweetId}; using original text", tweetId)
            None
        | None -> None

    let rec private toTwitterQrt (fxTweet: FxTweet) : TwitterQrt =
        let mediaList =
            fxTweet.media
            |> Option.bind _.all
            |> Option.defaultValue []
            |> List.map mapMediaItem
        let mediaUrls = mediaList |> List.map _.url
        {
            allSameType = allSameType mediaList
            combinedMediaUrl = None
            communityNote = communityNoteText fxTweet.community_note
            conversationID = fxTweet.id
            date = defaultArg fxTweet.created_at ""
            date_epoch = fxTweet.created_timestamp
            hasMedia = not mediaList.IsEmpty
            mediaURLs = mediaUrls
            media_extended = mediaList
            qrtURL = fxTweet.quote |> Option.map _.url |> Option.defaultValue ""
            text = fxTweet.text
            tweetID = fxTweet.id
            tweetURL = fxTweet.url
            user_name = fxTweet.author.name
            user_profile_image_url = defaultArg fxTweet.author.avatar_url ""
            user_screen_name = fxTweet.author.screen_name
            translation = mapTranslation fxTweet.id fxTweet.text fxTweet.translation
        }

    let rec toTweet (fxTweet: FxTweet) : Tweet =
        let mediaList =
            fxTweet.media
            |> Option.bind _.all
            |> Option.defaultValue []
            |> List.map mapMediaItem
        let mediaUrls = mediaList |> List.map _.url
        {
            date_epoch = fxTweet.created_timestamp
            mediaURLs = mediaUrls
            media_extended = mediaList
            qrt = fxTweet.quote |> Option.map toTwitterQrt
            qrtURL = fxTweet.quote |> Option.map _.url |> Option.defaultValue ""
            text = fxTweet.text
            tweetID = fxTweet.id
            tweetURL = fxTweet.url
            user_name = fxTweet.author.name
            user_profile_image_url = defaultArg fxTweet.author.avatar_url ""
            user_screen_name = fxTweet.author.screen_name
            translation = mapTranslation fxTweet.id fxTweet.text fxTweet.translation
        }
