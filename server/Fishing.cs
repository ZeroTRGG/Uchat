using System.Text;

namespace server;

internal static class Fishing
{
    private const string ResourceName = "Uchat-fishing.txt";
    private const int FrameHeight = 16;
    private const int FramesPerScene = 8;
    private const int IntroSceneCount = 3;
    private const int SceneCount = 8;
    private const int CamelChancePercent = 5;

    private sealed record Frame(string Text, int DelayMs);
    private static readonly Frame[][] Scenes = LoadScenes();

    public static async Task StreamAsync(HttpResponse response, CancellationToken cancellationToken)
    {
        response.ContentType = "text/plain; charset=utf-8";
        response.Headers.CacheControl = "no-store";
        response.Headers["X-Accel-Buffering"] = "no";

        foreach (var frame in GetPlayback())
        {
            await response.WriteAsync(frame.Text, cancellationToken);
            await response.Body.FlushAsync(cancellationToken);
            await Task.Delay(frame.DelayMs, cancellationToken);
        }
    }

    private static IEnumerable<Frame> GetPlayback()
    {
        for (int i = 0; i < IntroSceneCount; i++)
            foreach (var frame in Scenes[i])
                yield return frame;

        int camelIndex = Scenes.Length - 1;
        int ending = Random.Shared.Next(100) < CamelChancePercent
            ? camelIndex
            : Random.Shared.Next(IntroSceneCount, camelIndex);

        foreach (var frame in Scenes[ending])
            yield return frame;
    }

    private static Frame[][] LoadScenes()
    {
        using var reader = new StreamReader(typeof(Fishing).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidDataException($"Missing embedded resource {ResourceName}"));

        var scenes = new Frame[SceneCount][];
        for (int i = 0; i < scenes.Length; i++)
        {
            var scene = new Frame[FramesPerScene];
            for (int j = 0; j < scene.Length; j++)
                scene[j] = ReadFrame(reader, i + 1, j + 1);

            scenes[i] = scene;
        }
        return scenes;
    }

    private static Frame ReadFrame(TextReader reader, int scene, int frame)
    {
        string id = $"[{scene:D2}.{frame:D2}]";
        string? header;
        do
        {
            header = reader.ReadLine() ?? throw new InvalidDataException($"Missing frame {id}");
        } while (!header.StartsWith('['));

        if (header.Split(' ', StringSplitOptions.RemoveEmptyEntries) is not [var key, var delay, "ms"]
            || key != id || !int.TryParse(delay, out int delayMs) || delayMs < 0)
            throw new InvalidDataException($"Expected frame {id} with a delay in ms, got '{header}'");

        var text = new StringBuilder();
        if (scene != 1 || frame != 1)
            text.Append($"\u001b[{FrameHeight}A");

        for (int row = 1; row <= FrameHeight; row++)
        {
            var line = reader.ReadLine() ?? throw new InvalidDataException($"Missing row {row} in frame {id}");
            text.Append(line).Append("\u001b[K\r\n");
        }

        return new Frame(text.ToString(), delayMs);
    }
}
