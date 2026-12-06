# Telebot

[![Ask DeepWiki](https://deepwiki.com/badge.svg)](https://deepwiki.com/mstralenya/telebot)

A Telegram bot written in F# (.NET 11) that extracts and sends media from social media links in chats and inline mode.

## Features

- **Supported platforms**:
  - **Instagram**: Posts, Reels, share links, and Stories
  - **Twitter / X**: Tweets, photos, videos, and quote tweets (via FxTwitter API), with optional translation and original/translated toggle
  - **TikTok**: Videos and audio
  - **YouTube**: Videos via `yt-dlp`
- **Inline mode**: Share Twitter/X, TikTok, Instagram, and YouTube links directly via `@bot <url>`.
- **Async processing**: Backed by WolverineFx + Redis for concurrent message handling.
- **Media transcoding**: FFmpeg with software (`libx264`) or hardware VAAPI (`h264_vaapi`) encoding.
- **Observability**: Built-in Prometheus metrics (`/metrics`), health endpoint (`/health`), and structured Serilog console logging.
- **Access control**: Optional chat and user blacklisting.

## Requirements

- .NET 11 SDK (for local development)
- Redis (default: `127.0.0.1:6379`)
- `ffmpeg` / `ffprobe`, `yt-dlp`, and `deno` (bundled in the Docker image)

## Quick Start

### Docker Compose

See [`deploy/compose.yaml`](deploy/compose.yaml) for the full stack (`telebot`, `redis`, and `cloudflared`):

```bash
export TELEGRAM_BOT_TOKEN="<your-bot-token>"
docker compose -f deploy/compose.yaml up -d
```

### Local

```bash
export TELEGRAM_BOT_TOKEN="<your-bot-token>"
dotnet run
```

### Tests

```bash
dotnet test
```

## Configuration

| Variable | Default | Description |
| --- | --- | --- |
| `TELEGRAM_BOT_TOKEN` | *(required)* | Telegram Bot API token |
| `REDIS_CONNECTION_STRING` / `REDIS_URL` | `127.0.0.1:6379` | Redis connection string for WolverineFx |
| `SQLITE_DB_PATH` | `data/telebot.db` | SQLite database path (translation cache) |
| `METRICS_PORT` | `3001` | Port for Prometheus `/metrics` endpoint |
| `HEALTH_PORT` | `3002` | Port for `/health` and `/webapp` endpoints |
| `MAX_PARALLEL_MESSAGES` | `5` | Max concurrent bus messages |
| `WEBAPP_BASE_URL` | — | Public base URL for the original-tweet WebApp view |
| `INSTAGRAM_COOKIES_PATH` | — | Path to Netscape-format cookies for Instagram |
| `YOUTUBE_COOKIES_PATH` | — | Path to Netscape-format cookies for `yt-dlp` |
| `PROXY_URL` | — | HTTP proxy URL; enable per platform via `USE_PROXY_FOR_INSTAGRAM_REELS`, `USE_PROXY_FOR_INSTAGRAM_POSTS`, `USE_PROXY_FOR_TIKTOK`, `USE_PROXY_FOR_TWITTER`, `USE_PROXY_FOR_YOUTUBE` |
| `TWITTER_API_BASE` | `https://api.fxtwitter.com/` | FxTwitter-compatible API base URL |
| `TWITTER_TRANSLATION_LANG` | — | Target language code for tweet translation (e.g. `en`, `ru`) |
| `TWITTER_RICH_MESSAGES_ENABLED` | `false` | Enable Telegram rich messages for tweets |
| `LLM_TRANSLATION_ENABLED` | `false` | Use an LLM instead of FxTwitter for translations (`LLM_API_URL`, `LLM_API_TYPE`, `LLM_MODEL`, `LLM_SYSTEM_PROMPT`) |
| `FFMPEG_VIDEO_ENCODER` | `libx264` | FFmpeg video encoder (e.g. `h264_vaapi`) |
| `FFMPEG_VAAPI_DEVICE` | — | VAAPI render device (e.g. `/dev/dri/renderD128`) |
| `MAX_PARALLEL_VIDEO_ENCODES` | `1` | Max concurrent FFmpeg encode jobs |
| `BLACKLIST_CHAT_IDS` / `BLACKLIST_USER_IDS` | — | Comma/semicolon-separated chat or user IDs to ignore |

## Instagram Stories

Story links in the form `https://www.instagram.com/stories/<username>/<media-id>` are supported. Instagram normally requires an authenticated session to access Stories, so export Instagram cookies in Netscape format and set `INSTAGRAM_COOKIES_PATH` to that file. The bundled Compose configuration defaults to `/app/data/instagram-cookies.txt`.

## Endpoints

- `GET :<METRICS_PORT>/metrics` — Prometheus metrics
- `GET :<HEALTH_PORT>/health` — JSON health status (HTTP client & message bus)
- `GET :<HEALTH_PORT>/webapp?id=<id>` — Telegram WebApp viewer for original tweet text
