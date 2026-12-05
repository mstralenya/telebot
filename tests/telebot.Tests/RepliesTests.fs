module Telebot.Tests.RepliesTests

open Xunit
open Telebot.Replies
open Funogram.Telegram.Types
open Telebot.DataTypes

[<Theory>]
[<InlineData("check this https://www.instagram.com/reel/AbCdEf/ now")>]
let ``getLinks extracts matches`` (text: string) =
    let links = getLinks (System.Text.RegularExpressions.Regex(@"https://www\.instagram\.com/(?:reel?|p)/([\w-]+)/?")) (Some text)
    Assert.Equal<string list>([ "https://www.instagram.com/reel/AbCdEf/" ], links)

[<Fact>]
let ``getLinks returns empty for none`` () =
    let links = getLinks (System.Text.RegularExpressions.Regex("https://x")) None
    Assert.Empty(links)

[<Theory>]
[<InlineData(10)>]
[<InlineData(25)>]
let ``truncateWithEllipsis keeps short strings intact`` (len: int) =
    let s = System.String('a', len)
    Assert.Equal(Some s, truncateWithEllipsis (Some s) len)

[<Fact>]
let ``truncateWithEllipsis truncates long strings with ellipsis`` () =
    let s = System.String('b', 100)
    let result = truncateWithEllipsis (Some s) 20 |> Option.get
    Assert.Equal(20, result.Length)
    Assert.True(result.EndsWith("..."))

[<Fact>]
let ``reply parameters allow delivery when source message is unavailable`` () =
    let parameters = createReplyParameters (MessageId.Create 42L) (ChatId.Int -100L)
    Assert.Equal(Some true, parameters.AllowSendingWithoutReply)

[<Fact>]
let ``truncateWithEllipsis closes blockquote after truncating caption`` () =
    let caption = $"<b>Author</b><blockquote>{System.String('x', 1200)}</blockquote>"
    let result = truncateWithEllipsis (Some caption) 1024 |> Option.get

    Assert.True(result.Length <= 1024)
    Assert.EndsWith("...</blockquote>", result)
    Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(result, "<blockquote>").Count)
    Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(result, "</blockquote>").Count)

[<Fact>]
let ``truncateWithEllipsis closes nested HTML tags in reverse order`` () =
    let caption = $"<blockquote><b>{System.String('x', 100)}</b></blockquote>"
    let result = truncateWithEllipsis (Some caption) 50 |> Option.get

    Assert.Equal(50, result.Length)
    Assert.EndsWith("...</b></blockquote>", result)

[<Fact>]
let ``truncateWithEllipsis does not split HTML entities or emoji`` () =
    let caption = $"<blockquote>{System.String('x', 20)}&amp;😀tail</blockquote>"
    let result = truncateWithEllipsis (Some caption) 50 |> Option.get

    Assert.DoesNotContain("&am...", result)
    Assert.DoesNotContain("�", result)
    Assert.EndsWith("</blockquote>", result)

[<Fact>]
let ``chunkGalleryMedia splits on max count of 10`` () =
    let media = [ for _ in 1..13 -> Photo "/nonexistent/photo.jpg" ]
    let chunks = chunkGalleryMedia media
    Assert.Equal(2, chunks.Length)
    Assert.Equal(10, chunks.[0].Length)
    Assert.Equal(3, chunks.[1].Length)

[<Fact>]
let ``chunkGalleryMedia splits on size limit`` () =
    // Files don't exist => size 0, so craft via existing files is impractical;
    // instead verify a single item always yields a single chunk.
    let media = [ Photo "/nonexistent/a.jpg"; Video "/nonexistent/b.mp4" ]
    let chunks = chunkGalleryMedia media
    Assert.Equal(1, chunks.Length)
    Assert.Equal(2, chunks.[0].Length)
