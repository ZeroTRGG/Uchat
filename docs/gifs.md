# GIFs and stickers

## Stickers

Stickers are bundled with the client under `client/Assets/Stickers/<pack>/<name>.png`
and travel as a message whose whole body is `[[sticker:<pack>/<name>]]`.
Any PNG dropped into a new folder there becomes a new pack (names: `a-z`, `0-9`, `_`).

The `fluent` pack is from [Microsoft Fluent Emoji](https://github.com/microsoft/fluentui-emoji)
(3D style), MIT license; see `client/Assets/Stickers/fluent/LICENSE`.

## GIFs (KLIPY)

GIF search uses [KLIPY](https://klipy.com/docs). A sent GIF is a message whose whole body is
`[[gif:https://...]]`; the client only loads it from KLIPY's media hosts
(`static.klipy.com`, `static1.klipy.com`, `static2.klipy.com`), at most 3 MB, with a 10 s timeout.

KLIPY requires API calls and media loads to come from the user's app (not through our server)
and forbids caching its media, so the client calls KLIPY directly and keeps nothing on disk.

### Setting your API key

1. Create a key in the KLIPY Partner Panel: https://partner.klipy.com/ (API Keys).
   A testing key is limited to 100 requests per hour.
2. Give it to the client, one of:
   - environment variable `KLIPY_API_KEY` before starting the client, e.g.
     `KLIPY_API_KEY=your-key ./client/bin/Debug/net10.0/AeroChat localhost 5050`
   - or a file holding only the key:
     - macOS: `~/Library/Application Support/Uchat/klipy_api_key`
     - Windows: `%LOCALAPPDATA%\Uchat\klipy_api_key`
     - Linux: `~/.local/share/Uchat/klipy_api_key`

Never commit the key. Without a key the GIF tab says how to set one; stickers work regardless.
