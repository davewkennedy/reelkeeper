// Unit tests for FfprobeParser (owner: Dale): captured ffprobe JSON, no processes. SDD 4.3, 4.11.
using Reelkeeper.Core.Model;
using Reelkeeper.Media.Probe;
using Reelkeeper.TestKit;

namespace Reelkeeper.Media.Tests;

public class ParserTests
{
    static readonly DateTime Now = new(2026, 11, 24, 12, 0, 0, DateTimeKind.Utc);
    static readonly DateTime Mtime = new(2024, 1, 15, 20, 0, 0, DateTimeKind.Utc);
    static readonly Func<DateTime, TimeSpan> MinusEight = _ => TimeSpan.FromHours(-8);

    static string Json(string formatTags = "", string streamTags = "", string extra = "",
                       int w = 640, int h = 360, string avg = "30/1", string dur = "3.0") => $$"""
        { "streams": [ { "codec_type": "video", "codec_name": "h264", "width": {{w}}, "height": {{h}},
                         "avg_frame_rate": "{{avg}}", "r_frame_rate": "30/1", "tags": { {{streamTags}} } {{extra}} },
                       { "codec_type": "audio", "codec_name": "aac" } ],
          "format": { "format_name": "mov,mp4", "duration": "{{dur}}", "tags": { {{formatTags}} } } }
        """;

    static MediaInfo P(string json, string name = "clip.mp4") =>
        FfprobeParser.Parse(json, name, Mtime, Now, MinusEight, "fp").Media;

    [UnitFact("META-F-002")]
    public void QuickTimeCreationDateKeepsLocalTimeAndOffset()
    {
        var m = P(Json("\"com.apple.quicktime.creationdate\": \"2019-03-12T11:00:05-0700\", \"creation_time\": \"2019-03-12T18:00:05.000000Z\""));
        Assert.Equal(new DateTime(2019, 3, 12, 11, 0, 5), m.Captured!.Value.Local);
        Assert.Equal(-420, m.Captured.Value.OffsetMinutes);
        Assert.Equal(CaptureSource.QuickTimeCreationDate, m.Captured.Value.Source);
        Assert.False(m.Captured.Value.Assumed);
    }

    [UnitFact("META-F-002")]
    public void UtcCreationTimeIsConvertedWithThePcOffsetAndMarkedAssumed()
    {
        var m = P(Json("\"creation_time\": \"2021-07-04T09:15:00.000000Z\""));
        Assert.Equal(new DateTime(2021, 7, 4, 1, 15, 0), m.Captured!.Value.Local);
        Assert.Null(m.Captured.Value.OffsetMinutes);
        Assert.Equal(CaptureSource.CreationTime, m.Captured.Value.Source);
        Assert.True(m.Captured.Value.Assumed);
    }

    [UnitFact("META-F-002")]
    public void GoProCreationTimeIsTakenAsTheLocalWallClock()
    {
        var m = P(Json("\"creation_time\": \"2023-08-10T07:30:00.000000Z\"", "\"handler_name\": \"GoPro AVC\""), "GX010123.MP4");
        Assert.Equal("GoPro", m.CameraMake);
        Assert.Equal(new DateTime(2023, 8, 10, 7, 30, 0), m.Captured!.Value.Local);
        Assert.False(m.Captured.Value.Assumed);
    }

    [UnitFact("META-F-002")]
    public void ImplausibleDatesFallThroughToTheFileNameThenTheFileTime()
    {
        var epoch = Json("\"creation_time\": \"1904-01-01T00:00:00.000000Z\"");
        var named = P(epoch, "VID_20190312_101500.mp4");
        Assert.Equal(CaptureSource.FileName, named.Captured!.Value.Source);
        Assert.Equal(new DateTime(2019, 3, 12, 10, 15, 0), named.Captured.Value.Local);
        var future = P(Json("\"creation_time\": \"2031-01-01T00:00:00.000000Z\""), "holiday.mp4");
        Assert.Equal(CaptureSource.FileMtime, future.Captured!.Value.Source);
        Assert.Equal(new DateTime(2024, 1, 15, 12, 0, 0), future.Captured.Value.Local);   // 20:00 UTC - 8 h
    }

    [UnitTheory("META-F-002")]
    [InlineData("VID_20190312_101500", 2019, 3, 12, 10, 15, 0)]
    [InlineData("IMG_20190312_101500", 2019, 3, 12, 10, 15, 0)]
    [InlineData("20190312_101500", 2019, 3, 12, 10, 15, 0)]
    [InlineData("2019-03-12 10.15.00", 2019, 3, 12, 10, 15, 0)]
    [InlineData("VID-20190312-WA0001", 2019, 3, 12, 0, 0, 0)]
    [InlineData("PXL_20190312_181500123", 2019, 3, 12, 10, 15, 0)]   // Pixel names are UTC
    public void FileNamePatterns(string name, int y, int mo, int d, int h, int mi, int s) =>
        Assert.Equal(new DateTime(y, mo, d, h, mi, s), FfprobeParser.FromFileName(name + ".mp4", MinusEight));

    [UnitTheory("META-F-002")]
    [InlineData("GX010123")]
    [InlineData("VID_20191332_101500")]   // month 13
    [InlineData("holiday")]
    public void NonDateNamesGiveNoDate(string name) => Assert.Null(FfprobeParser.FromFileName(name + ".mp4", MinusEight));

    [UnitTheory("META-F-001")]
    [InlineData("+33.2559-116.3750+180.000/", 33.2559, -116.375)]
    [InlineData("+48.8584+002.2945/", 48.8584, 2.2945)]
    [InlineData("-33.8688+151.2093+010.000/", -33.8688, 151.2093)]
    [InlineData("+3315.354-11622.500/", 33.2559, -116.375)]   // DDMM.mmm form
    public void Iso6709(string s, double lat, double lon)
    {
        var (la, lo) = FfprobeParser.ParseIso6709(s);
        Assert.Equal(lat, la!.Value, 3);
        Assert.Equal(lon, lo!.Value, 3);
    }

    [UnitTheory("META-F-001")]
    [InlineData("+00.0000+000.0000/")]
    [InlineData("+95.0000+000.0000/")]
    [InlineData("garbage")]
    public void InvalidOrEmptyGpsIsIgnored(string s) => Assert.Equal((null, null), FfprobeParser.ParseIso6709(s));

    [UnitFact("META-F-001")]
    public void CameraAndGpsFromTags()
    {
        var m = P(Json("\"location\": \"+48.8584+002.2945/\", \"com.android.manufacturer\": \"Google\", \"com.android.model\": \"Pixel 6\""));
        Assert.Equal(("Google", "Pixel 6"), (m.CameraMake, m.CameraModel));
        Assert.Equal(new GeoPoint(48.8584, 2.2945), m.Location);
    }

    [UnitFact("META-F-001")]
    public void RotationGivesDisplayDimensions()
    {
        var m = P(Json(extra: ", \"side_data_list\": [ { \"side_data_type\": \"Display Matrix\", \"rotation\": -90 } ]",
                       w: 1920, h: 1080));
        Assert.Equal((1080, 1920), (m.Width, m.Height));
    }

    [UnitFact("META-F-001")]
    public void FrameRateDurationCodecAndFingerprint()
    {
        var m = P(Json(avg: "30000/1001", dur: "12.345"));
        Assert.Equal(29.97, m.Fps, 2);
        Assert.Equal(TimeSpan.FromMilliseconds(12345), m.Duration);
        Assert.Equal("h264", m.Codec);
        Assert.Equal("fp", m.Fingerprint);
    }

    [UnitFact("CAT-F-005")]
    public void NoVideoStreamOrBadJsonIsAProbeError()
    {
        Assert.Throws<ProbeException>(() => P("""{ "streams": [ { "codec_type": "audio" } ], "format": {} }"""));
        Assert.Throws<ProbeException>(() => P("not json"));
    }
}
