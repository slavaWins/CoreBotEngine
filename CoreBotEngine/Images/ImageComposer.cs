using CoreBotEngine.Commons;
using CoreBotEngine.Configs;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace CoreBotEngine.Images
{
    public enum ELayerFit
    {
        /// <summary> Заполнить весь квадрат, лишнее обрезать (для фона). Scale > 1 — приблизить </summary>
        Cover = 1,

        /// <summary> Вписать: большая сторона слоя = Scale * размер картинки </summary>
        Contain = 2,
    }

    public class ImageLayer
    {
        /// <summary> Путь от папки Assets бота ("Layers/Cars/car_1.png") или абсолютный </summary>
        public string Path { get; set; } = "";

        public ELayerFit Fit { get; set; } = ELayerFit.Contain;

        /// <summary> Contain: доля размера картинки (0.4 = 40%). Cover: 1 = ровно заполнить </summary>
        public float Scale { get; set; } = 1f;

        /// <summary> Сдвиг центра слоя от центра картинки в долях размера: -0.5 левый край, +0.5 правый </summary>
        public float OffsetX { get; set; }

        /// <summary> Сдвиг по вертикали в долях размера: -0.5 верх, +0.5 низ </summary>
        public float OffsetY { get; set; }

        public float Opacity { get; set; } = 1f;
    }

    /// <summary>
    /// Описание картинки из слоёв. Итог всегда квадрат Size x Size (1:1).
    ///   new ImageComposition()
    ///       .Background("Layers/Backgrounds/bg_1.png")
    ///       .Layer("Layers/Cars/car_1.png", scale: 0.4f, offsetX: -0.25f, offsetY: 0.2f)
    ///       .Layer("Layers/Characters/char_1.png", scale: 0.6f);
    /// Одинаковые слои и параметры дают одинаковый Key — картинка собирается один раз и берётся из кэша.
    /// </summary>
    public class ImageComposition(int size = 1024)
    {
        public int Size { get; } = size;

        public int JpegQuality { get; set; } = 90;

        public List<ImageLayer> Layers { get; } = new();

        /// <summary> Фон: заполняет квадрат с обрезкой краёв </summary>
        public ImageComposition Background(string path, float scale = 1f, float offsetX = 0f, float offsetY = 0f)
        {
            Layers.Add(new ImageLayer { Path = path, Fit = ELayerFit.Cover, Scale = scale, OffsetX = offsetX, OffsetY = offsetY });
            return this;
        }

        /// <summary> Слой поверх: scale — доля размера картинки, offset — сдвиг от центра в долях размера </summary>
        public ImageComposition Layer(string path, float scale = 1f, float offsetX = 0f, float offsetY = 0f, float opacity = 1f)
        {
            Layers.Add(new ImageLayer { Path = path, Fit = ELayerFit.Contain, Scale = scale, OffsetX = offsetX, OffsetY = offsetY, Opacity = opacity });
            return this;
        }

        /// <summary>
        /// Сид собранной картинки: хэш слоёв, параметров и самих файлов (если файл слоя заменить — сид поменяется).
        /// </summary>
        public string GetKey()
        {
            var sb = new StringBuilder();
            sb.Append(CultureInfo.InvariantCulture, $"v1|{Size}|{JpegQuality}");

            foreach (var l in Layers)
            {
                var file = new FileInfo(BotAssets.Resolve(l.Path));
                sb.Append(CultureInfo.InvariantCulture,
                    $"|{l.Path}:{(file.Exists ? file.Length : 0)}:{(file.Exists ? file.LastWriteTimeUtc.Ticks : 0)}:{(int)l.Fit}:{l.Scale:0.####}:{l.OffsetX:0.####}:{l.OffsetY:0.####}:{l.Opacity:0.##}");
            }

            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
            return Convert.ToHexString(hash)[..16].ToLowerInvariant();
        }
    }

    /// <summary> Собранная картинка: Key — её сид, Path — файл в кэше (его и отдаём в AddImage) </summary>
    public record ComposedImage(string Key, string Path, bool IsNew);

    /// <summary>
    /// Склейка слоёв в одну картинку 1:1 с кэшем на диске.
    /// ТГ/ВК тоже кэшируют загрузку по пути файла — повторная комбинация не грузится заново.
    /// </summary>
    public class ImageComposer(BotEngineSettings settings)
    {
        private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new();

        public string CacheDir => string.IsNullOrWhiteSpace(settings.ImageCacheDir)
            ? Path.Combine(AppContext.BaseDirectory, "Cache", "Composed")
            : settings.ImageCacheDir;

        public async Task<ComposedImage> ComposeAsync(ImageComposition composition, CancellationToken ct = default)
        {
            if (composition.Layers.Count == 0) throw new ArgumentException("ImageComposition has no layers");

            var key = composition.GetKey();
            var path = Path.Combine(CacheDir, key + ".jpg");

            if (File.Exists(path)) return new ComposedImage(key, path, false);

            var gate = _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
            await gate.WaitAsync(ct);

            try
            {
                if (File.Exists(path)) return new ComposedImage(key, path, false);

                Directory.CreateDirectory(CacheDir);
                await RenderAsync(composition, path, ct);

                Log.Information("[Images] composed {Key} ({Layers} layers)", key, composition.Layers.Count);
                return new ComposedImage(key, path, true);
            }
            finally
            {
                gate.Release();
            }
        }

        private static async Task RenderAsync(ImageComposition c, string path, CancellationToken ct)
        {
            int size = c.Size;

            // ImageSharp 4: Color больше не приводится к пикселю неявно
            using var canvas = new Image<Rgba32>(size, size, Color.White.ToPixel<Rgba32>());

            foreach (var layer in c.Layers)
            {
                var file = BotAssets.Resolve(layer.Path);
                if (!File.Exists(file)) throw new FileNotFoundException("Image layer not found", file);

                using var img = await Image.LoadAsync<Rgba32>(file, ct);

                double k = layer.Fit == ELayerFit.Cover
                    ? Math.Max((double)size / img.Width, (double)size / img.Height) * layer.Scale
                    : size * layer.Scale / Math.Max(img.Width, img.Height);

                int w = Math.Max(1, (int)Math.Round(img.Width * k));
                int h = Math.Max(1, (int)Math.Round(img.Height * k));

                img.Mutate(x => x.Resize(w, h));

                int left = (int)Math.Round(size / 2.0 + layer.OffsetX * size - w / 2.0);
                int top = (int)Math.Round(size / 2.0 + layer.OffsetY * size - h / 2.0);

                canvas.Mutate(x => x.DrawImage(img, new Point(left, top), layer.Opacity));
            }

            var tmp = path + ".tmp";
            await canvas.SaveAsJpegAsync(tmp, new JpegEncoder { Quality = c.JpegQuality }, ct);
            File.Move(tmp, path, overwrite: true);
        }
    }
}
