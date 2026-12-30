using System.Diagnostics;

namespace SpotifyLyricsIsland
{
    /// <summary>
    /// 六個歌詞解析器的離線內嵌 Fixture 驗證（Debug.Assert）。
    /// </summary>
    public static class LyricParserSelfTest
    {
        public static void RunAll()
        {
            // S1: 增強型 LRC
            var s1 = LrclibService.ParseLrc("[00:12.34]<00:12.34>He<00:12.60>llo");
            Debug.Assert(s1.Count == 1 && s1[0].IsWordSynced && s1[0].Words.Count == 2);
            Debug.Assert(s1[0].Text == "Hello" && s1[0].Words[0].StartMs == 12340 && s1[0].Words[1].StartMs == 12600);

            // S2: Musixmatch RichSync
            var s2 = MusixmatchService.ParseRichSync(
                "[{\"ts\":12.34,\"te\":15.20,\"l\":\"Hello\",\"x\":\"<0>He<200>llo\"}]");
            Debug.Assert(s2.IsSynced && s2.HasWordTiming && s2.Lines[0].Words.Count == 2);
            Debug.Assert(s2.Lines[0].Words[0].StartMs == 12340 && s2.Lines[0].Words[0].EndMs == 12540);
            Debug.Assert(s2.Lines[0].Words[1].EndMs == 15200);

            // S3: NetEase YRC (字長為厘秒 * 10)
            var s3 = NeteaseProvider.ParseYrc("[12000,3000](12000,25,0)He(12250,40,0)llo");
            Debug.Assert(s3.Count == 1 && s3[0].Words.Count == 2);
            Debug.Assert(s3[0].Words[0].EndMs == 12250 && s3[0].Words[1].EndMs == 12650);

            // S4: QQ QRC (含相對/絕對時間戳與 &apos;)
            var s4 = QqMusicProvider.ParseQrc(
                "<LyricContent>[12000,3000](12000,200)It(12200,300)&apos;s</LyricContent>");
            Debug.Assert(s4.Count == 1 && s4[0].Words.Count == 2 && s4[0].Text == "It's");

            // S5: Kugou KRC (含全域 offset 與行內相對時間)
            var s5 = KugouProvider.ParseKrc("[offset:500]\n[1000,2000]<0,200,0>Hi<200,300,0>!");
            Debug.Assert(s5.Count == 1 && s5[0].TimeMs == 1500 && s5[0].Words[1].StartMs == 1700);

            // S6: Qishui JSON (19 位 track_id 字串與 startMs 陣列)
            var s6Tracks = QishuiService.ParseSearchJson(
                "{\"data\":{\"items\":[{\"track_id\":\"7312345678901234567\",\"title\":\"Test\",\"artists\":[{\"name\":\"Singer\"}]}]}}");
            Debug.Assert(s6Tracks.Count == 1 && s6Tracks[0].TrackId == "7312345678901234567");

            var s6Lines = QishuiService.ParseLyricJson(
                "{\"data\":{\"lines\":[{\"startMs\":1000,\"words\":[{\"startMs\":1000,\"endMs\":1300,\"text\":\"Hi\"}]}]}}");
            Debug.Assert(s6Lines.Count == 1 && s6Lines[0].IsWordSynced && s6Lines[0].Text == "Hi");
        }
    }
}
