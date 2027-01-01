using System.Buffers.Binary;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Concerts.Api.Services;
using SkiaSharp;

namespace Concerts.Api.Tests;

public class PhotoTests(EditorApp app) : IClassFixture<EditorApp>
{
    private async Task<int> ConcertAsync(string band, string date = "2025-12-10") =>
        (await app.AddAsync(new { kind = "Concert", date, acts = new[] { new { band, role = "Headliner" } } })).Id();

    private async Task<HttpResponseMessage> SendAsync(int concert, byte[] photo, string taken = "") =>
        await app.Editor.PostAsync($"/api/concerts/{concert}/photos{(taken == "" ? "" : $"?taken={taken}")}", new ByteArrayContent(photo));

    private async Task<JsonElement> AddAsync(int concert, byte[] photo, string taken = "")
    {
        var resp = await SendAsync(concert, photo, taken);
        Assert.True(resp.IsSuccessStatusCode, await resp.Content.ReadAsStringAsync());
        return await resp.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<SKBitmap> PictureAsync(int id, string size) =>
        SKBitmap.Decode(await app.CreateClient().GetByteArrayAsync($"/api/photos/{id}/{size}"));

    [Fact]
    public async Task A_sideways_photo_with_a_location_comes_out_upright_without_it()
    {
        var id = await ConcertAsync("Sideways Band");
        var sideways = TestPhotos.Jpeg(1200, 900, orientation: 6, latitude: true); // red is the left half as the sensor saw it
        Assert.Contains("Exif", Encoding.Latin1.GetString(sideways));
        var photo = (await AddAsync(id, sideways, "2025-12-10T21:30:00")).GetProperty("photo");
        Assert.Equal((900, 1200, "2025-12-10T21:30:00"), (photo.GetProperty("width").GetInt32(), photo.GetProperty("height").GetInt32(), photo.Str("takenAt")));

        using var full = await PictureAsync(photo.Id(), "full");
        Assert.Equal((900, 1200), (full.Width, full.Height));
        // turned a quarter clockwise, so what was on the left is at the top
        Assert.True(full.GetPixel(450, 200) is { Red: > 200, Blue: < 60 }, full.GetPixel(450, 200).ToString());
        Assert.True(full.GetPixel(450, 1000) is { Red: < 60, Blue: > 200 }, full.GetPixel(450, 1000).ToString());

        var bytes = await app.CreateClient().GetByteArrayAsync($"/api/photos/{photo.Id()}/full");
        var text = Encoding.Latin1.GetString(bytes);
        Assert.StartsWith("RIFF", text);
        Assert.DoesNotContain("EXIF", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("XMP ", text);
        Assert.Equal(["full", "small"], app.Files(photo).Select(f => f.Split('-')[1].Replace(".webp", "")).Order());
    }

    [Fact]
    public async Task A_festivals_photos_can_say_whose_set_theyre_from()
    {
        object Bill(params object[] acts) => new { kind = "Festival", date = "2025-06-13", endDate = "2025-06-15", festival = "Tagged Fest", acts };
        var fest = await app.AddAsync(Bill(new { band = "Sunday Headliner", role = "Headliner", day = "2025-06-15" }, new { band = "Friday Opener", role = "Opener", day = "2025-06-13" }));
        int Act(JsonElement c, string band) => c.Items("acts").Single(a => a.GetProperty("band").Str("name") == band).Id();
        var (sunday, friday) = (Act(fest, "Sunday Headliner"), Act(fest, "Friday Opener"));
        int? ActOf(JsonElement p) => p.GetProperty("actId").ValueKind == JsonValueKind.Null ? null : p.GetProperty("actId").GetInt32();
        async Task<Dictionary<int, int?>> Now() => (await app.CreateClient().GetFromJsonAsync<List<JsonElement>>($"/api/photos?concert={fest.Id()}"))!.ToDictionary(p => p.Id(), ActOf);
        Task<HttpResponseMessage> Say(int? act, params int[] ids) => app.Editor.PutAsJsonAsync("/api/photos/act", new { ids, actId = act });

        // as it's added
        var file = TestPhotos.Jpeg(311, 200);
        var resp = await app.Editor.PostAsync($"/api/concerts/{fest.Id()}/photos?taken=2025-06-15T21:52:00&act={sunday}", new ByteArrayContent(file));
        var first = (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("photo");
        Assert.Equal(sunday, ActOf(first));
        var second = (await AddAsync(fest.Id(), TestPhotos.Jpeg(312, 200))).GetProperty("photo");
        Assert.Null(ActOf(second));

        // several at once, later; and by sending one again
        Assert.Equal(HttpStatusCode.OK, (await Say(friday, first.Id(), second.Id())).StatusCode);
        Assert.All((await Now()).Values, a => Assert.Equal(friday, a));
        await app.Editor.PostAsync($"/api/concerts/{fest.Id()}/photos?act={sunday}", new ByteArrayContent(file));
        Assert.Equal((sunday, friday), ((await Now())[first.Id()], (await Now())[second.Id()]));
        await app.Editor.PostAsync($"/api/concerts/{fest.Id()}/photos", new ByteArrayContent(file)); // without saying, it stays
        Assert.Equal(sunday, (await Now())[first.Id()]);

        // only a band that played there, only photos that are there, and only when signed in
        var other = await app.AddAsync(new { kind = "Concert", date = "2025-07-01", acts = new[] { new { band = "Sunday Headliner", role = "Headliner" } } });
        Assert.Equal(HttpStatusCode.BadRequest, (await Say(Act(other, "Sunday Headliner"), first.Id())).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Say(sunday, first.Id(), 999_999)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Editor.PostAsync($"/api/concerts/{fest.Id()}/photos?act=999999", new ByteArrayContent(TestPhotos.Jpeg(313, 200)))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.CreateClient().PutAsJsonAsync("/api/photos/act", new { ids = new[] { first.Id() }, actId = friday })).StatusCode);

        // off the line-up: the photo stays, without a band
        var edited = await app.Editor.PutAsJsonAsync($"/api/concerts/{fest.Id()}", Bill(new { id = sunday, band = "Sunday Headliner", role = "Headliner", day = "2025-06-15" }));
        Assert.True(edited.IsSuccessStatusCode, await edited.Content.ReadAsStringAsync());
        Assert.Equal((sunday, (int?)null), ((await Now())[first.Id()], (await Now())[second.Id()]));

        // moved to another show they played, it's still theirs; to one they didn't, it isn't
        var moved = await (await app.Editor.PutAsJsonAsync($"/api/photos/{first.Id()}", new { concertId = other.Id() })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(Act(other, "Sunday Headliner"), ActOf(moved));
        moved = await (await app.Editor.PutAsJsonAsync($"/api/photos/{first.Id()}", new { concertId = await ConcertAsync("Somebody Else") })).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Null(ActOf(moved));
        Assert.Equal(HttpStatusCode.OK, (await Say(null, second.Id())).StatusCode);
    }

    [Fact]
    public async Task A_link_to_a_shows_photos_previews_one_of_them()
    {
        var id = await ConcertAsync("Gallery Band");
        await AddAsync(id, TestPhotos.Jpeg(301, 400), "2025-12-10T20:00:00");
        var wide = (await AddAsync(id, TestPhotos.Jpeg(402, 300), "2025-12-10T21:00:00")).GetProperty("photo");
        var html = await app.CreateClient().GetStringAsync($"/gallery?concert={id}");
        Assert.Contains("content=\"Gallery Band: 2 photos\"", html);
        Assert.Contains($"content=\"http://localhost/gallery?concert={id}\"", html);
        var image = $"/api/photos/{wide.Id()}/screen?v={wide.Str("v")}";
        Assert.Contains($"content=\"http://localhost{image}\"", html);
        Assert.Equal("image/webp", (await app.CreateClient().GetAsync(image)).Content.Headers.ContentType?.MediaType);
        // nothing to show yet: the concert's own preview
        Assert.Contains("content=\"Photoless Band\"", await app.CreateClient().GetStringAsync($"/gallery?concert={await ConcertAsync("Photoless Band")}"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public async Task Every_way_of_holding_the_phone_gives_the_same_photo(int orientation)
    {
        var id = await ConcertAsync($"Turned {orientation}");
        var photo = (await AddAsync(id, TestPhotos.Held(orientation))).GetProperty("photo");
        using var full = await PictureAsync(photo.Id(), "full");
        Assert.Equal((320, 240), (full.Width, full.Height));
        // a red, a green, a blue and a white corner
        Assert.True(full.GetPixel(40, 30) is { Red: > 200, Green: < 80, Blue: < 80 }, "top left");
        Assert.True(full.GetPixel(280, 30) is { Red: < 80, Green: > 100, Blue: < 80 }, "top right");
        Assert.True(full.GetPixel(40, 210) is { Red: < 80, Green: < 80, Blue: > 200 }, "bottom left");
        Assert.True(full.GetPixel(280, 210) is { Red: > 200, Green: > 200, Blue: > 200 }, "bottom right");
    }

    [Fact]
    public async Task A_photo_keeps_its_size_and_has_smaller_copies()
    {
        var photo = (await AddAsync(await ConcertAsync("Big Photo"), TestPhotos.Jpeg(4000, 3000))).GetProperty("photo");
        foreach (var (size, width, height) in new[] { ("full", 4000, 3000), ("screen", 2560, 1920), ("small", 800, 600) })
        {
            using var picture = await PictureAsync(photo.Id(), size);
            Assert.Equal((width, height), (picture.Width, picture.Height));
        }
        var got = await app.CreateClient().GetAsync($"/api/photos/{photo.Id()}/screen?v={photo.Str("v")}");
        Assert.Equal("image/webp", got.Content.Headers.ContentType?.MediaType);
        Assert.Contains("immutable", got.Headers.CacheControl!.ToString());
        Assert.Equal(HttpStatusCode.NotFound, (await app.CreateClient().GetAsync($"/api/photos/{photo.Id()}/huge")).StatusCode);
        var saved = await app.CreateClient().GetAsync($"/api/photos/{photo.Id()}/full?download=true");
        Assert.Equal($"concert-2025-12-10-{photo.Id()}.webp", saved.Content.Headers.ContentDisposition!.FileName);
    }

    [Fact]
    public async Task The_same_photo_is_kept_once_and_can_move()
    {
        var (first, second) = (await ConcertAsync("First Show"), await ConcertAsync("Second Show", "2025-12-11"));
        var bytes = TestPhotos.Jpeg(300, 200, quality: 91);
        var photo = (await AddAsync(first, bytes)).GetProperty("photo");
        var again = await AddAsync(second, bytes);
        Assert.True(again.GetProperty("already").GetBoolean());
        Assert.Equal((photo.Id(), first), (again.GetProperty("photo").Id(), again.GetProperty("photo").GetProperty("concertId").GetInt32()));

        (await app.Editor.PutAsJsonAsync($"/api/photos/{photo.Id()}", new { concertId = second })).EnsureSuccessStatusCode();
        Assert.Empty((await app.Editor.GetFromJsonAsync<List<JsonElement>>($"/api/photos?concert={first}"))!);
        Assert.Equal(photo.Id(), Assert.Single((await app.Editor.GetFromJsonAsync<List<JsonElement>>($"/api/photos?concert={second}"))!).Id());
        Assert.Equal(HttpStatusCode.BadRequest, (await app.Editor.PutAsJsonAsync($"/api/photos/{photo.Id()}", new { concertId = 999_999 })).StatusCode);
    }

    [Fact]
    public async Task A_concert_has_its_first_photos_in_the_order_of_the_night_and_takes_them_with_it()
    {
        var id = await ConcertAsync("Photographed");
        var ids = new List<int>();
        for (var i = 0; i < 8; i++) // the last has no time, and the rest are sent in the wrong order
            ids.Add((await AddAsync(id, TestPhotos.Jpeg(200 + i, 100), i == 7 ? "" : $"2025-12-10T2{(7 - i) % 4}:{10 + i}:00")).GetProperty("photo").Id());
        var concert = await app.Editor.GetFromJsonAsync<JsonElement>($"/api/concerts/{id}");
        Assert.Equal(8, concert.GetProperty("photoCount").GetInt32());
        var shown = concert.Items("photos");
        Assert.Equal(6, shown.Count);
        Assert.Equal(shown.Select(p => p.Str("takenAt")).Order(), shown.Select(p => p.Str("takenAt")));
        Assert.Equal(ids[7], (await app.Editor.GetFromJsonAsync<List<JsonElement>>($"/api/photos?concert={id}"))![^1].Id());

        // editing the concert leaves them
        (await app.Editor.PutAsJsonAsync($"/api/concerts/{id}", new { kind = "Concert", date = "2025-12-10", acts = new[] { new { band = "Photographed", role = "Headliner" } } })).EnsureSuccessStatusCode();
        var files = (await app.Editor.GetFromJsonAsync<List<JsonElement>>($"/api/photos?concert={id}"))!.SelectMany(app.Files).ToList();
        Assert.Equal(16, files.Count);

        (await app.Editor.DeleteAsync($"/api/photos/{ids[0]}")).EnsureSuccessStatusCode();
        Assert.Equal(14, files.Count(f => File.Exists(Path.Combine(app.PhotosDir, f))));
        (await app.Editor.DeleteAsync($"/api/concerts/{id}")).EnsureSuccessStatusCode();
        Assert.DoesNotContain(files, f => File.Exists(Path.Combine(app.PhotosDir, f)));
        Assert.Equal(HttpStatusCode.NotFound, (await app.CreateClient().GetAsync($"/api/photos/{ids[3]}/small")).StatusCode);
    }

    [Fact]
    public async Task What_isnt_a_photo_is_explained_and_leaves_no_files()
    {
        var id = await ConcertAsync("Not A Photo");
        async Task Refused(byte[] data, string why)
        {
            var resp = await SendAsync(id, data);
            Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
            Assert.Contains(why, await resp.Content.ReadAsStringAsync());
        }
        var before = Directory.Exists(app.PhotosDir) ? Directory.GetFiles(app.PhotosDir).Length : 0;
        await Refused("<svg onload=x>"u8.ToArray(), "JPEG, PNG or WebP");
        await Refused([0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3, 4], "damaged");
        await Refused(new byte[PhotoStore.MaxBytes + 1], "too big (over 40 MB)");
        await Refused(TestPhotos.HugePng(10_000, 7_000), "over 64 megapixels");
        Assert.Equal(before, Directory.Exists(app.PhotosDir) ? Directory.GetFiles(app.PhotosDir).Length : 0);
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(999_999, TestPhotos.Jpeg(20, 20))).StatusCode);
    }

    [Fact]
    public async Task Anyone_can_look_and_only_editors_can_change()
    {
        var id = await ConcertAsync("Public Photos");
        var photo = (await AddAsync(id, TestPhotos.Jpeg(210, 120, quality: 77))).GetProperty("photo").Id();
        var visitor = app.CreateClient();
        Assert.NotEmpty((await visitor.GetFromJsonAsync<List<JsonElement>>("/api/photos"))!);
        Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync($"/api/photos/{photo}/small")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.PostAsync($"/api/concerts/{id}/photos", new ByteArrayContent(TestPhotos.Jpeg(20, 20)))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.PutAsJsonAsync($"/api/photos/{photo}", new { concertId = id })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await visitor.DeleteAsync($"/api/photos/{photo}")).StatusCode);
    }
}

public static class TestPhotos
{
    public static List<string> Files(this TestApp app, JsonElement photo) =>
        Directory.GetFiles(app.PhotosDir, $"{photo.Str("v")}*").Select(f => Path.GetFileName(f)!).ToList();

    /// <summary>A JPEG, red on the left and blue on the right, with what a phone writes into one.</summary>
    public static byte[] Jpeg(int width, int height, int orientation = 1, bool latitude = false, int quality = 92)
    {
        using var bitmap = new SKBitmap(width, height);
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.Blue);
            using var red = new SKPaint { Color = SKColors.Red };
            canvas.DrawRect(0, 0, width / 2f, height, red);
        }
        return WithExif(Encode(bitmap, quality), orientation, latitude);
    }

    /// <summary>One picture, 320 × 240 with a colour in each quarter, as the sensor has it when the phone's held each way.</summary>
    public static byte[] Held(int orientation)
    {
        var sideways = orientation >= 5;
        using var bitmap = new SKBitmap(sideways ? 240 : 320, sideways ? 320 : 240);
        for (var x = 0; x < bitmap.Width; x++)
            for (var y = 0; y < bitmap.Height; y++)
            {
                // where this sensor pixel is in the upright picture (the EXIF standard's eight cases)
                var (ux, uy) = orientation switch
                {
                    2 => (319 - x, y), 3 => (319 - x, 239 - y), 4 => (x, 239 - y),
                    5 => (y, x), 6 => (319 - y, x), 7 => (319 - y, 239 - x), 8 => (y, 239 - x),
                    _ => (x, y),
                };
                bitmap.SetPixel(x, y, (ux < 160, uy < 120) switch { (true, true) => SKColors.Red, (false, true) => SKColors.Green, (true, false) => SKColors.Blue, _ => SKColors.White });
            }
        return WithExif(Encode(bitmap, 95), orientation, false);
    }

    private static byte[] Encode(SKBitmap bitmap, int quality)
    {
        using var image = SKImage.FromBitmap(bitmap);
        return image.Encode(SKEncodedImageFormat.Jpeg, quality).ToArray();
    }

    /// <summary>The header of a PNG that says it's enormous, which has to be enough to turn it away.</summary>
    public static byte[] HugePng(int width, int height)
    {
        var png = TestPictures.Png(4, 4);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), width);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), height);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), Crc(png.AsSpan(12, 17)));
        return png;
    }

    private static uint Crc(ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++) crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }
        return ~crc;
    }

    // an APP1 segment right after the start of the file, with the orientation and, when asked, a GPS latitude
    private static byte[] WithExif(byte[] jpeg, int orientation, bool latitude)
    {
        var tiff = new List<byte>("MM\0*"u8.ToArray());
        void U16(int v) => tiff.AddRange([(byte)(v >> 8), (byte)v]);
        void U32(int v) { U16(v >> 16); U16(v & 0xFFFF); }
        void Entry(int tag, int type, int count, Action value) { U16(tag); U16(type); U32(count); value(); }
        U32(8);
        U16(latitude ? 2 : 1);
        Entry(0x0112, 3, 1, () => { U16(orientation); U16(0); });
        if (latitude) Entry(0x8825, 4, 1, () => U32(38));
        U32(0);
        if (latitude)
        {
            U16(2); // at 38: N, and 52° 57' 11"
            Entry(1, 2, 2, () => tiff.AddRange("N\0\0\0"u8.ToArray()));
            Entry(2, 5, 3, () => U32(68));
            U32(0);
            foreach (var n in new[] { 52, 1, 57, 1, 11, 1 }) U32(n);
        }
        var body = new List<byte>("Exif\0\0"u8.ToArray());
        body.AddRange(tiff);
        var length = body.Count + 2;
        return [.. jpeg[..2], 0xFF, 0xE1, (byte)(length >> 8), (byte)length, .. body, .. jpeg[2..]];
    }
}
