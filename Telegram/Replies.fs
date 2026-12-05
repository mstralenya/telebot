module Telebot.Replies

open System
open System.Text
open System.Text.RegularExpressions
open System.IO
open Funogram.Api
open Funogram.Telegram
open Funogram.Telegram.Bot
open Funogram.Telegram.Types
open Serilog
open Telebot.DataTypes
open Telebot.Ffmpeg
open Telebot.VideoDownloader

module Reply =
    let createVideoFileWithCaption file caption =
        VideoFile { File = file; Caption = caption; ReplyMarkup = None }

    let createVideoFile file = createVideoFileWithCaption file None

    let createGallery files caption =
        Gallery
            {
                Media = List.ofArray files
                Caption = caption
                ReplyMarkup = None
            }

    let createAudioFile audio = AudioFile audio

    /// Creates a Message reply.
    let createMessage text = Message (text, None)

    let withMarkup (markup: Markup) (reply: Reply) =
        match reply with
        | VideoFile vf -> VideoFile { vf with ReplyMarkup = Some markup }
        | Gallery g -> Gallery { g with ReplyMarkup = Some markup }
        | Message (txt, _) -> Message (txt, Some markup)
        | AudioFile af -> AudioFile af
        | RichMessage (html, _, fallback) -> RichMessage (html, Some markup, fallback)

let getLinks (regex: Regex) (text: string option) =
    text
    |> Option.map (fun text -> regex.Matches text |> Seq.cast<Match> |> Seq.map _.Value |> Seq.toList)
    |> Option.defaultValue List.empty

let createReplyParameters (messageId: MessageId) (chatId: ChatId) =
    ReplyParameters.Create(messageId.MessageId, chatId, allowSendingWithoutReply = true)

let private htmlTagRegex =
    Regex(@"^<\s*(/?)\s*([A-Za-z0-9-]+)[^>]*>$", RegexOptions.Compiled)

let private voidHtmlTags =
    set [ "br"; "hr"; "img"; "input"; "meta"; "link" ]

/// Truncates an HTML-formatted Telegram message without leaving formatting tags open.
/// The returned string never exceeds maxLength, including its markup.
let truncateWithEllipsis (input: string option) (maxLength: int) : string option =
    match input with
    | Some str ->
        if str.Length <= maxLength then
            Some str
        elif maxLength <= 0 then
            Some String.Empty
        elif maxLength <= 3 then
            Some(str.Substring(0, maxLength))
        else
            let result = StringBuilder(maxLength)
            let openTags = ResizeArray<string>()

            let closingTagsLength () =
                openTags |> Seq.sumBy (fun tag -> tag.Length + 3)

            let canAppend tokenLength =
                result.Length + tokenLength + 3 + closingTagsLength () <= maxLength

            let mutable index = 0
            let mutable truncated = false

            while index < str.Length && not truncated do
                if str[index] = '<' then
                    let tagEnd = str.IndexOf('>', index)
                    if tagEnd < 0 then
                        truncated <- true
                    else
                        let token = str.Substring(index, tagEnd - index + 1)
                        let tagMatch = htmlTagRegex.Match(token)

                        if not tagMatch.Success then
                            if canAppend token.Length then
                                result.Append(token) |> ignore
                                index <- tagEnd + 1
                            else
                                truncated <- true
                        else
                            let tagName = tagMatch.Groups[2].Value.ToLowerInvariant()
                            let isClosing = tagMatch.Groups[1].Value = "/"
                            let isSelfClosing = token.TrimEnd().EndsWith("/>") || voidHtmlTags.Contains tagName

                            if isClosing && openTags.Count > 0 && openTags[openTags.Count - 1] = tagName then
                                let openTag = openTags[openTags.Count - 1]
                                openTags.RemoveAt(openTags.Count - 1)
                                if canAppend token.Length then
                                    result.Append(token) |> ignore
                                    index <- tagEnd + 1
                                else
                                    openTags.Add(openTag)
                                    truncated <- true
                            elif not isClosing && not isSelfClosing then
                                openTags.Add(tagName)
                                if canAppend token.Length then
                                    result.Append(token) |> ignore
                                    index <- tagEnd + 1
                                else
                                    openTags.RemoveAt(openTags.Count - 1)
                                    truncated <- true
                            elif canAppend token.Length then
                                result.Append(token) |> ignore
                                index <- tagEnd + 1
                            else
                                truncated <- true
                else
                    // Keep HTML entities and UTF-16 surrogate pairs intact.
                    let tokenLength =
                        if str[index] = '&' then
                            let entityEnd = str.IndexOf(';', index)
                            if entityEnd > index && entityEnd - index <= 10 then entityEnd - index + 1 else 1
                        elif Char.IsHighSurrogate(str[index]) && index + 1 < str.Length && Char.IsLowSurrogate(str[index + 1]) then
                            2
                        else
                            1

                    if canAppend tokenLength then
                        result.Append(str, index, tokenLength) |> ignore
                        index <- index + tokenLength
                    else
                        truncated <- true

            result.Append("...") |> ignore
            for tag in Seq.rev openTags do
                result.Append("</").Append(tag).Append('>') |> ignore

            Some(result.ToString())
    | None -> None


let createUpdateContext () : UpdateContext =
    let config =
        Config.defaultConfig
        |> Config.withReadTokenFromEnv "TELEGRAM_BOT_TOKEN"
    {
        Update = Update.Create(0L)
        Config = config
        Me = User.Create(0L, false, "bot")
    }

let sendRequestAsync (req: 'TReq) (ctx: UpdateContext) =
    async {
        let! res = req |> api ctx.Config
        match res with
        | Ok _ -> ()
        | Error err ->
            Log.Error($"Telegram API request failed: {err.ErrorCode} - {err.Description}")
    }


let private tryDeleteFileAsync (filePath: string) =
    async {
        try
            do! deleteFileAsync filePath
        with ex ->
            Log.Warning(ex, "Failed to delete temporary file {FilePath}", filePath)
    }

let private sendMediaWithCaption
    (fileToSend: string)
    (caption: string option)
    (replyMarkup: Markup option)
    (messageId: MessageId)
    (chatId: ChatId)
    (ctx: UpdateContext)
    =
    async {
        try
            use stream = File.OpenRead fileToSend
            let req =
                Req.SendPhoto.Make(
                    chatId,
                    InputFile.File(fileToSend, stream),
                    parseMode = ParseMode.HTML,
                    replyParameters = createReplyParameters messageId chatId,
                    ?caption = caption,
                    ?replyMarkup = replyMarkup
                )

            do! sendRequestAsync req ctx
        finally
            tryDeleteFileAsync fileToSend |> Async.RunSynchronously
    }

let private sendVideoWithThumbnailAsync
    (videoPath: string)
    (caption: string option)
    (replyMarkup: Markup option)
    (messageId: MessageId)
    (chatId: ChatId)
    (ctx: UpdateContext)
    =
    async {
        let! thumbnailPath = getVideoThumbnailAsync videoPath
        try
            let! duration, width, height = getVideoSizeAsync videoPath
            use videoStream = File.OpenRead videoPath
            let videoFile = InputFile.File(videoPath, videoStream)
            let thumbStreamOpt = thumbnailPath |> Option.map File.OpenRead
            try
                let thumbnail =
                    Option.map2 (fun thumb stream -> InputFile.File(thumb, stream)) thumbnailPath thumbStreamOpt
                let req =
                    Req.SendVideo.Make(
                        chatId,
                        videoFile,
                        parseMode = ParseMode.HTML,
                        replyParameters = createReplyParameters messageId chatId,
                        showCaptionAboveMedia = true,
                        disableNotification = true,
                        supportsStreaming = true,
                        ?thumbnail = thumbnail,
                        ?width = width,
                        ?height = height,
                        ?duration = duration,
                        ?caption = caption,
                        ?replyMarkup = replyMarkup
                    )
                do! sendRequestAsync req ctx
            finally
                thumbStreamOpt |> Option.iter _.Dispose()
        finally
            thumbnailPath |> Option.iter (fun thumb -> tryDeleteFileAsync thumb |> Async.RunSynchronously)
            tryDeleteFileAsync videoPath |> Async.RunSynchronously
    }

let private sendAudioAsync (audioPath: string) (messageId: MessageId) (chatId: ChatId) (ctx: UpdateContext) =
    async {
        try
            use stream = File.OpenRead audioPath
            let req =
                Req.SendAudio.Make(
                    chatId,
                    InputFile.File(audioPath, stream),
                    replyParameters = createReplyParameters messageId chatId,
                    disableNotification = true
                )

            do! sendRequestAsync req ctx
        finally
            tryDeleteFileAsync audioPath |> Async.RunSynchronously
    }

let private createMediaInputAsync (media: GalleryDisplay) : Async<InputMedia * IDisposable> =
    async {
        match media with
        | Photo p ->
            let stream = File.OpenRead p
            let input = InputMedia.Photo(InputMediaPhoto.Create("photo", InputFile.File(p, stream), parseMode = ParseMode.HTML))
            return input, (stream :> IDisposable)
        | Video v ->
            let! duration, width, height = getVideoSizeAsync v
            let stream = File.OpenRead v
            let input =
                InputMedia.Video(
                    InputMediaVideo.Create(
                        "video",
                        InputFile.File(v, stream),
                        parseMode = ParseMode.HTML,
                        ?duration = duration,
                        ?width = width,
                        ?height = height
                    )
                )
            return input, (stream :> IDisposable)
    }

let internal getMediaSize (media: GalleryDisplay) =
    let path =
        match media with
        | Photo p -> p
        | Video v -> v
    if File.Exists path then FileInfo(path).Length else 0L

/// Chunks gallery media based on count (max 10) and total size (max 48MB)
let internal chunkGalleryMedia (mediaList: GalleryDisplay list) =
    let maxCount = 10
    let maxSize = 48L * 1024L * 1024L // 48 MB

    let rec chunkRec currentChunk currentChunkSize currentCount remaining itemsAcc =
        match remaining with
        | [] ->
            if List.isEmpty currentChunk then itemsAcc
            else List.rev currentChunk :: itemsAcc
        | item :: tail ->
            let itemSize = getMediaSize item
            let newChunkSize = currentChunkSize + itemSize
            let newCount = currentCount + 1

            if (newChunkSize > maxSize || newCount > maxCount) && not (List.isEmpty currentChunk) then
                chunkRec [item] itemSize 1 tail (List.rev currentChunk :: itemsAcc)
            else
                chunkRec (item :: currentChunk) newChunkSize newCount tail itemsAcc

    chunkRec [] 0L 0 mediaList [] |> List.rev

let private sendMediaGalleryAsync
    (media: GalleryDisplay list)
    (caption: string option)
    (replyMarkup: Markup option)
    (messageId: MessageId)
    (chatId: ChatId)
    (ctx: UpdateContext)
    =
    async {
        try
            let chunks = chunkGalleryMedia media

            let textReq =
                caption
                |> Option.map (fun msg ->
                    let req =
                        Req.SendMessage.Make(
                            chatId,
                            msg,
                            replyParameters = createReplyParameters messageId chatId,
                            parseMode = ParseMode.HTML,
                            ?replyMarkup = replyMarkup
                        )

                    sendRequestAsync req ctx)

            let mediaReqs =
                chunks
                |> List.map (fun chunk ->
                    async {
                        match chunk with
                        | [] -> ()
                        // Single item chunks must be sent using the specific photo/video send methods
                        // as sendMediaGroup requires at least 2 items.
                        | [ Photo p ] ->
                            use stream = File.OpenRead p
                            let req =
                                Req.SendPhoto.Make(
                                    chatId,
                                    InputFile.File(p, stream),
                                    parseMode = ParseMode.HTML,
                                    replyParameters = createReplyParameters messageId chatId
                                )
                            do! sendRequestAsync req ctx
                        | [ Video v ] ->
                            do! sendVideoWithThumbnailAsync v None None messageId chatId ctx
                        | multipleMedia ->
                            let! prepared =
                                multipleMedia
                                |> List.map createMediaInputAsync
                                |> Async.Parallel

                            try
                                let g = prepared |> Array.map fst
                                let req =
                                    Req.SendMediaGroup.Make(
                                        chatId,
                                        g,
                                        disableNotification = true,
                                        replyParameters = createReplyParameters messageId chatId
                                    )
                                do! sendRequestAsync req ctx
                            finally
                                prepared |> Array.iter (fun (_, disposable) -> disposable.Dispose())
                    })

            let requests =
                match textReq with
                | Some textReq -> textReq :: mediaReqs
                | None -> mediaReqs

            for request in requests do
                do! request
        finally
            // Always delete all temporary files and thumbnails
            let pathsToDelete =
                media
                |> Seq.collect (fun m ->
                    match m with
                    | Photo p -> seq [ p ]
                    | Video v -> seq [ v; getThumbnailName v ])

            for path in pathsToDelete do
                if File.Exists path then
                    tryDeleteFileAsync path |> Async.RunSynchronously
    }

/// Sends a reply back to the chat that produced the original message.
let rec replyAsync (reply: Reply, messageId: MessageId, chatId: ChatId, ctx: UpdateContext) : Async<unit> =
    async {
        match reply with
        | RichMessage (_, _, fallback) when not (Config.get().TwitterRichMessagesEnabled) ->
            // Apply the kill switch to queued rich replies too.
            do! replyAsync (fallback, messageId, chatId, ctx)
        | RichMessage (html, markup, fallback) ->
            let req =
                Req.SendRichMessage.Make(
                    chatId,
                    InputRichMessage.Create(html = html),
                    replyParameters = createReplyParameters messageId chatId,
                    ?replyMarkup = markup
                )
            let! result = req |> api ctx.Config
            match result with
            | Ok _ ->
                // The prepared gallery is only needed if Telegram rejects the rich message.
                match fallback with
                | Gallery gallery ->
                    for media in gallery.Media do
                        match media with
                        | Photo path -> do! deleteFileAsync path
                        | Video path ->
                            do! deleteFileAsync path
                            do! deleteFileAsync (getThumbnailName path)
                | _ -> ()
            | Error error ->
                Log.Warning("Rich message rejected ({Code}): {Description}. Sending regular reply.", error.ErrorCode, error.Description)
                do! replyAsync (fallback, messageId, chatId, ctx)

        | VideoFile videoFile ->
            let! videoPath = shrinkVideoIfNeededAsync videoFile.File
            let fileInfo = FileInfo videoPath

            if fileInfo.Length > 50L * 1024L * 1024L then
                Log.Information $"File size is greater than 50 MB. Deleting file: %s{videoPath}"
                do! deleteFileAsync videoPath
            else
                let caption = truncateWithEllipsis videoFile.Caption 1024
                do! sendVideoWithThumbnailAsync videoPath caption videoFile.ReplyMarkup messageId chatId ctx

        | AudioFile audioFile ->
            do! sendAudioAsync audioFile messageId chatId ctx

        | Gallery imageGallery ->
            let caption = truncateWithEllipsis imageGallery.Caption 1024
            let maxTelegramFileSize = 50L * 1024L * 1024L

            let! processedMedia =
                imageGallery.Media
                |> List.map (function
                    | Photo p -> async { return Some (Photo p) }
                    | Video v ->
                        async {
                            let! shrunk = shrinkVideoIfNeededAsync v
                            if File.Exists shrunk && FileInfo(shrunk).Length > maxTelegramFileSize then
                                Log.Information $"Gallery video size is greater than 50 MB. Deleting file: %s{shrunk}"
                                do! tryDeleteFileAsync shrunk
                                return None
                            else
                                return Some (Video shrunk)
                        })
                |> Async.Parallel

            match processedMedia |> Array.choose id |> List.ofArray with
            | [] ->
                match caption with
                | Some msg ->
                    do! replyAsync (Message (msg, imageGallery.ReplyMarkup), messageId, chatId, ctx)
                | None -> ()
            | [ singleMedia ] ->
                match singleMedia with
                | Photo p -> do! sendMediaWithCaption p caption imageGallery.ReplyMarkup messageId chatId ctx
                | Video v -> do! sendVideoWithThumbnailAsync v caption imageGallery.ReplyMarkup messageId chatId ctx
            | media -> do! sendMediaGalleryAsync media caption imageGallery.ReplyMarkup messageId chatId ctx

        | Message (message, markup) ->
            let req =
                Req.SendMessage.Make(
                    chatId,
                    message,
                    replyParameters = createReplyParameters messageId chatId,
                    parseMode = ParseMode.HTML,
                    ?replyMarkup = markup
                )

            do! sendRequestAsync req ctx
    }
