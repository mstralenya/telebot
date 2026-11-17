module Telebot.Tests.TranslationTests

open Xunit
open Telebot.Translation

let private withEnvType envType url =
    resolveEndpoint envType url

[<Theory>]
[<InlineData("openai", "https://api.openai.com/v1", "https://api.openai.com/v1/chat/completions")>]
[<InlineData("openai_compat", "https://api.openai.com/v1/", "https://api.openai.com/v1/chat/completions")>]
[<InlineData("llama_cpp", "https://host/api.openai.com/v1/chat/completions", "https://host/api.openai.com/v1/chat/completions")>]
[<InlineData("llama.cpp", "http://localhost:8080", "http://localhost:8080/v1/chat/completions")>]
let ``openai-style types resolve to chat completions`` (envType, input, expected) =
    let url, kind = withEnvType (Some envType) input
    Assert.Equal(expected, url)
    Assert.Equal("openai", kind)

[<Theory>]
[<InlineData("ollama", "http://localhost:11434", "http://localhost:11434/api/chat")>]
[<InlineData("ollama_chat", "http://localhost:11434/", "http://localhost:11434/api/chat")>]
[<InlineData("ollama_chat", "http://localhost:11434/api", "http://localhost:11434/api/chat")>]
[<InlineData("ollama_chat", "http://localhost:11434/api/", "http://localhost:11434/api/chat")>]
[<InlineData("ollama_chat", "http://localhost:11434/api/chat", "http://localhost:11434/api/chat")>]
let ``ollama chat types resolve to api chat`` (envType, input, expected) =
    let url, kind = withEnvType (Some envType) input
    Assert.Equal(expected, url)
    Assert.Equal("ollama_chat", kind)

[<Theory>]
[<InlineData("http://localhost:11434/api/generate")>]
[<InlineData("http://localhost:11434/api")>]
let ``ollama_generate type resolves to generate endpoint`` (input) =
    let url, kind = withEnvType (Some "ollama_generate") input
    Assert.Equal("http://localhost:11434/api/generate", url)
    Assert.Equal("ollama_generate", kind)

[<Theory>]
[<InlineData("https://api.example.com/v1", "https://api.example.com/v1/chat/completions", "openai")>]
[<InlineData("http://localhost:11434", "http://localhost:11434/api/chat", "ollama_chat")>]
[<InlineData("http://localhost:11434/api/generate", "http://localhost:11434/api/generate", "ollama_generate")>]
let ``without a type hint the endpoint is auto-detected`` (input, expectedUrl, expectedKind) =
    let url, kind = withEnvType None input
    Assert.Equal(expectedUrl, url)
    Assert.Equal(expectedKind, kind)

[<Theory>]
[<InlineData("Hello", "Hello")>]
[<InlineData("<think>reasoning</think>Answer", "Answer")>]
[<InlineData("Before<think>hidden</think>After", "BeforeAfter")>]
[<InlineData("<think>only thinking</think>", "")>]
[<InlineData("", "")>]
let ``cleanThinkingTags strips reasoning blocks`` (input, expected) =
    Assert.Equal(expected, cleanThinkingTags input)

[<Theory>]
[<InlineData("ru", "Привет, как дела?", true)>]
[<InlineData("ru", "The quick brown fox jumps over the lazy dog", false)>]
[<InlineData("ru", "mi mujer en mi entierro", false)>]
[<InlineData("en", "The quick brown fox jumps over the lazy dog", true)>]
[<InlineData("en", "just ok", true)>]
[<InlineData("en", "mi mujer en mi entierro", false)>]
[<InlineData("en", "Hallo, wie geht es dir heute?", false)>]
[<InlineData("en", "Bonjour mes amis", false)>]
[<InlineData("ru", "12345 !@#", true)>]
let ``target language detection only skips text already in the requested language`` (targetLang, input, expected) =
    Assert.Equal(expected, isLikelyTargetLanguage targetLang input)

[<Fact>]
let ``cached provider error is replaced with original rich message`` () =
    let original = "<b>Author</b><blockquote>Original tweet</blockquote><img src=\"https://cdn.example/photo.jpg\"/>"
    let cached = {
        OriginalText = original
        TranslatedText = "<b>Author</b><blockquote><i>【TL EN→RU】</i><br>You&#39;re using an older version of DeepL.<br>Вы используете старую версию DeepL.</blockquote>"
    }
    let result = sanitizeCachedTranslation cached
    Assert.Equal(original, result.OriginalText)
    Assert.Equal(original, result.TranslatedText)

[<Fact>]
let ``valid cached translation is preserved`` () =
    let cached = { OriginalText = "Original"; TranslatedText = "Перевод" }
    Assert.Equal(cached, sanitizeCachedTranslation cached)
