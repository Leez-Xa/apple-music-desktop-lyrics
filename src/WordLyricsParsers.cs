using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace AMLyrics {
 internal sealed class RawTextSegment {
  public double StartSeconds;
  public double EndSeconds;
  public string Text = "";
  public bool IsTimed;
 }

 public static class WordLyricsParsers {
  internal static void BuildTrimmedLineAndWords(IList<RawTextSegment> segments, out string trimmedText, out List<LyricWord> words) {
   words = new List<LyricWord>();
   if (segments == null || segments.Count == 0) {
    trimmedText = "";
    return;
   }

   var sb = new StringBuilder();
   for (int i = 0; i < segments.Count; i++) {
    if (segments[i] != null && !string.IsNullOrEmpty(segments[i].Text)) {
     sb.Append(segments[i].Text);
    }
   }

   string untrimmed = sb.ToString();
   int trimStart = 0;
   while (trimStart < untrimmed.Length && char.IsWhiteSpace(untrimmed[trimStart])) {
    trimStart++;
   }

   int trimEnd = untrimmed.Length;
   while (trimEnd > trimStart && char.IsWhiteSpace(untrimmed[trimEnd - 1])) {
    trimEnd--;
   }

   if (trimStart >= trimEnd) {
    trimmedText = "";
    return;
   }

   trimmedText = untrimmed.Substring(trimStart, trimEnd - trimStart);
   int cursor = 0;
   for (int i = 0; i < segments.Count; i++) {
    RawTextSegment seg = segments[i];
    if (seg == null || string.IsNullOrEmpty(seg.Text)) continue;
    int segStart = cursor;
    int segEnd = cursor + seg.Text.Length;
    cursor = segEnd;
    if (!seg.IsTimed) continue;

    int s = Math.Max(segStart, trimStart);
    int e = Math.Min(segEnd, trimEnd);
    if (e <= s) continue;

    int charIndex = s - trimStart;
    int len = e - s;
    string subText = trimmedText.Substring(charIndex, len);
    words.Add(new LyricWord(seg.StartSeconds, seg.EndSeconds, subText, charIndex, len));
   }
  }

  public static List<LyricWord> ValidateAndNormalizeWords(string lineText, IList<LyricWord> rawWords) {
   var result = new List<LyricWord>();
   if (string.IsNullOrEmpty(lineText) || rawWords == null || rawWords.Count == 0) {
    return result;
   }

   bool hasNonWhitespaceWord = false;
   bool hasPositiveDuration = false;

   for (int i = 0; i < rawWords.Count; i++) {
    LyricWord w = rawWords[i];
    if (w == null || string.IsNullOrEmpty(w.Text) || w.Length <= 0) continue;
    if (w.StartCharIndex < 0 || w.StartCharIndex + w.Length > lineText.Length) continue;
    if (!string.Equals(lineText.Substring(w.StartCharIndex, w.Length), w.Text, StringComparison.Ordinal)) continue;

    double start = double.IsNaN(w.StartSeconds) || double.IsInfinity(w.StartSeconds) ? 0 : Math.Max(0, w.StartSeconds);
    double end = double.IsNaN(w.EndSeconds) || double.IsInfinity(w.EndSeconds) ? start : Math.Max(start, w.EndSeconds);

    if (!string.IsNullOrWhiteSpace(w.Text)) hasNonWhitespaceWord = true;
    if (end > start) hasPositiveDuration = true;

    result.Add(new LyricWord(start, end, w.Text, w.StartCharIndex, w.Length));
   }

   if (!hasNonWhitespaceWord || !hasPositiveDuration) {
    return new List<LyricWord>();
   }

   return result;
  }

  sealed class AuxPair {
   public double Delta;
   public int MainIndex;
   public int AuxIndex;
  }

  public static void MergeAuxiliaryLines(LyricDocument mainDoc, LyricDocument transDoc, LyricDocument romDoc, double toleranceSeconds = 0.35) {
   if (mainDoc == null || mainDoc.Lines == null || mainDoc.Lines.Count == 0 || !mainDoc.IsSynchronized) {
    return;
   }
   double tol = double.IsNaN(toleranceSeconds) || double.IsInfinity(toleranceSeconds) ? 0.35 : Math.Max(0, toleranceSeconds);
   MergeSingleAuxiliary(mainDoc.Lines, transDoc, true, tol);
   MergeSingleAuxiliary(mainDoc.Lines, romDoc, false, tol);
  }

  static void MergeSingleAuxiliary(List<LyricLine> mainLines, LyricDocument auxDoc, bool isTranslation, double toleranceSeconds) {
   if (auxDoc == null || auxDoc.Lines == null || auxDoc.Lines.Count == 0 || !auxDoc.IsSynchronized) {
    return;
   }

   var auxTexts = new string[auxDoc.Lines.Count];
   for (int a = 0; a < auxDoc.Lines.Count; a++) {
    LyricLine auxLine = auxDoc.Lines[a];
    if (auxLine == null) continue;
    string primary, rom, trans;
    LyricsTrackResolver.ExtractParts(auxLine, out primary, out rom, out trans);
    auxTexts[a] = primary;
   }

   var pairs = new List<AuxPair>();
   for (int a = 0; a < auxDoc.Lines.Count; a++) {
    if (string.IsNullOrWhiteSpace(auxTexts[a])) continue;
    double auxTs = auxDoc.Lines[a].TimestampSeconds;
    for (int m = 0; m < mainLines.Count; m++) {
     LyricLine mainLine = mainLines[m];
     if (mainLine == null || string.IsNullOrWhiteSpace(mainLine.Text)) continue;
     string existing = isTranslation ? mainLine.Translation : mainLine.Romanization;
     if (!string.IsNullOrWhiteSpace(existing)) continue;

     double delta = Math.Abs(mainLine.TimestampSeconds - auxTs);
     if (delta <= toleranceSeconds) {
      pairs.Add(new AuxPair { Delta = delta, MainIndex = m, AuxIndex = a });
     }
    }
   }

   if (pairs.Count == 0) return;

   pairs.Sort((x, y) => {
    int cmp = x.Delta.CompareTo(y.Delta);
    if (cmp != 0) return cmp;
    cmp = x.AuxIndex.CompareTo(y.AuxIndex);
    if (cmp != 0) return cmp;
    return x.MainIndex.CompareTo(y.MainIndex);
   });

   var usedMain = new bool[mainLines.Count];
   var usedAux = new bool[auxDoc.Lines.Count];
   for (int i = 0; i < pairs.Count; i++) {
    AuxPair p = pairs[i];
    if (usedMain[p.MainIndex] || usedAux[p.AuxIndex]) continue;
    usedMain[p.MainIndex] = true;
    usedAux[p.AuxIndex] = true;
    if (isTranslation) mainLines[p.MainIndex].Translation = auxTexts[p.AuxIndex];
    else mainLines[p.MainIndex].Romanization = auxTexts[p.AuxIndex];
   }
  }
 }

 public static class YrcParser {
  static readonly Regex OffsetRegex = new Regex(@"\[offset:([+-]?\d+)\]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
  static readonly Regex LineHeaderRegex = new Regex(@"^\s*\[(\d+),(\d+)(?:,\d+)?\]", RegexOptions.Compiled);
  static readonly Regex WordTokenRegex = new Regex(@"\((\d+),(\d+)(?:,\d+)?\)", RegexOptions.Compiled);
  static readonly Regex DetectLineRegex = new Regex(@"^\s*\[\d+,\d+(?:,\d+)?\]\s*\(\d+,\d+(?:,\d+)?\)", RegexOptions.Multiline | RegexOptions.Compiled);

  public static bool LooksLikeYrc(string text) {
   if (string.IsNullOrWhiteSpace(text)) return false;
   return DetectLineRegex.IsMatch(text);
  }

  public static LyricDocument Parse(string yrcText, string source, string transLrc = null, string romLrc = null) {
   if (yrcText == null) throw new ArgumentNullException("yrcText");
   var document = new LyricDocument { Source = source ?? "" };
   double offset = 0;
   foreach (Match m in OffsetRegex.Matches(yrcText)) {
    long val;
    if (long.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out val)) {
     offset = val / 1000.0;
    }
   }

   var lines = new List<LyricLine>();
   foreach (string original in yrcText.Replace("\r", "").Split('\n')) {
    string trimmed = original.Trim().TrimStart('\uFEFF');
    if (trimmed.Length == 0) continue;
    if (trimmed.StartsWith("{", StringComparison.Ordinal) && trimmed.EndsWith("}", StringComparison.Ordinal)) continue;

    Match header = LineHeaderRegex.Match(trimmed);
    if (!header.Success) continue;

    long lineStartMs;
    if (!long.TryParse(header.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out lineStartMs)) continue;
    double lineStartSec = Math.Max(0, lineStartMs / 1000.0 - offset);
    string rest = trimmed.Substring(header.Length);

    MatchCollection wordMatches = WordTokenRegex.Matches(rest);
    if (wordMatches.Count == 0) {
     string plain = rest.Trim();
     lines.Add(new LyricLine(lineStartSec, plain));
     continue;
    }

    var segments = new List<RawTextSegment>();
    if (wordMatches[0].Index > 0) {
     segments.Add(new RawTextSegment {
      Text = rest.Substring(0, wordMatches[0].Index),
      IsTimed = false
     });
    }

    for (int i = 0; i < wordMatches.Count; i++) {
     Match wm = wordMatches[i];
     int textStart = wm.Index + wm.Length;
     int textEnd = (i + 1 < wordMatches.Count) ? wordMatches[i + 1].Index : rest.Length;
     string segText = rest.Substring(textStart, textEnd - textStart);
     if (segText.Length == 0) continue;

     long wStartMs, wDurMs;
     long.TryParse(wm.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out wStartMs);
     long.TryParse(wm.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out wDurMs);
     double ws = Math.Max(0, wStartMs / 1000.0 - offset);
     double we = ws + Math.Max(0, wDurMs / 1000.0);
     segments.Add(new RawTextSegment {
      StartSeconds = ws,
      EndSeconds = we,
      Text = segText,
      IsTimed = true
     });
    }

    string lineText;
    List<LyricWord> candidateWords;
    WordLyricsParsers.BuildTrimmedLineAndWords(segments, out lineText, out candidateWords);
    var line = new LyricLine(lineStartSec, lineText);
    line.Words = WordLyricsParsers.ValidateAndNormalizeWords(lineText, candidateWords);
    lines.Add(line);
   }

   if (lines.Count > 0) {
    document.Lines = lines.OrderBy(l => l.TimestampSeconds).ToList();
    document.IsSynchronized = true;
   }

   LyricDocument transDoc = ParseAuxLrcOrYrc(transLrc);
   LyricDocument romDoc = ParseAuxLrcOrYrc(romLrc);
   WordLyricsParsers.MergeAuxiliaryLines(document, transDoc, romDoc, 0.35);
   return document;
  }

  static LyricDocument ParseAuxLrcOrYrc(string auxText) {
   if (string.IsNullOrWhiteSpace(auxText)) return null;
   return LooksLikeYrc(auxText) ? Parse(auxText, "") : LrcParser.Parse(auxText, "");
  }
 }

 public static class QrcParser {
  static readonly byte[] PrimaryKey = Encoding.ASCII.GetBytes("!@#)(*$%123ZXC!@!@#)(NHL");
  static readonly byte[] ReversedBlockKey = Encoding.ASCII.GetBytes("!@#)(NHL123ZXC!@!@#)(*$%");
  static readonly Regex OffsetRegex = new Regex(@"\[offset:([+-]?\d+)\]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
  static readonly Regex LineHeaderRegex = new Regex(@"^\s*\[(\d+),(\d+)\]", RegexOptions.Compiled);
  static readonly Regex WordTokenRegex = new Regex(@"\((\d+),(\d+)\)", RegexOptions.Compiled);
  static readonly Regex DetectPlainQrcRegex = new Regex(@"^\s*\[\d+,\d+\][^\r\n(]+\(\d+,\d+\)", RegexOptions.Multiline | RegexOptions.Compiled);
  static readonly Regex NumericEntityRegex = new Regex(@"&#(x[0-9A-Fa-f]+|\d+);", RegexOptions.Compiled);

  public static bool LooksLikeHexPayload(string text) {
   if (string.IsNullOrWhiteSpace(text)) return false;
   int hexCount = 0;
   for (int i = 0; i < text.Length; i++) {
    char c = text[i];
    if (char.IsWhiteSpace(c)) continue;
    if (!IsHexChar(c)) return false;
    hexCount++;
   }
   return hexCount >= 32 && (hexCount % 2 == 0);
  }

  public static bool LooksLikeQrc(string text) {
   if (string.IsNullOrWhiteSpace(text)) return false;
   if (LooksLikeHexPayload(text)) return true;
   if (text.IndexOf("Lyric_1", StringComparison.OrdinalIgnoreCase) >= 0 &&
       text.IndexOf("LyricContent", StringComparison.OrdinalIgnoreCase) >= 0) {
    return true;
   }
   return DetectPlainQrcRegex.IsMatch(text);
  }

  static bool IsHexChar(char c) {
   return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
  }

  static int HexVal(char c) {
   if (c >= '0' && c <= '9') return c - '0';
   if (c >= 'a' && c <= 'f') return c - 'a' + 10;
   if (c >= 'A' && c <= 'F') return c - 'A' + 10;
   throw new FormatException("Invalid hex character.");
  }

  static byte[] ParseHexBytes(string hexPayload) {
   if (string.IsNullOrWhiteSpace(hexPayload)) throw new FormatException("Empty QRC hex payload.");
   var clean = new StringBuilder(hexPayload.Length);
   for (int i = 0; i < hexPayload.Length; i++) {
    char c = hexPayload[i];
    if (char.IsWhiteSpace(c)) continue;
    if (!IsHexChar(c)) throw new FormatException("Non-hex character in QRC payload.");
    clean.Append(c);
   }
   if (clean.Length == 0 || (clean.Length % 2) != 0) throw new FormatException("Invalid QRC hex payload length.");
   int byteCount = clean.Length / 2;
   var bytes = new byte[byteCount];
   for (int i = 0; i < byteCount; i++) {
    bytes[i] = (byte)((HexVal(clean[i * 2]) << 4) | HexVal(clean[i * 2 + 1]));
   }
   return bytes;
  }

  public static string DecryptHex(string hexPayload) {
   byte[] cipherBytes = ParseHexBytes(hexPayload);
   int blockLen = cipherBytes.Length - (cipherBytes.Length % 8);
   if (blockLen <= 0) throw new FormatException("QRC hex payload is shorter than a TripleDES block.");

   string plain;
   Exception primaryError;
   if (TryDecryptAndDecompressZlib(cipherBytes, blockLen, PrimaryKey, out plain, out primaryError)) {
    return plain;
   }

   Exception fallbackError;
   if (TryDecryptAndDecompressZlib(cipherBytes, blockLen, ReversedBlockKey, out plain, out fallbackError)) {
    return plain;
   }

   throw new InvalidDataException("Failed to decrypt or decompress QRC hex payload.", primaryError ?? fallbackError);
  }

  static bool TryDecryptAndDecompressZlib(byte[] cipherBytes, int blockLen, byte[] key, out string plainText, out Exception error) {
   plainText = null;
   error = null;
   try {
    byte[] decrypted;
    using (var des = TripleDES.Create()) {
     des.Mode = CipherMode.ECB;
     des.Padding = PaddingMode.None;
     des.Key = key;
     using (ICryptoTransform decryptor = des.CreateDecryptor()) {
      decrypted = decryptor.TransformFinalBlock(cipherBytes, 0, blockLen);
     }
    }

    if (decrypted == null || decrypted.Length < 3 || (decrypted[0] & 0x0F) != 8) {
     error = new InvalidDataException("Decrypted QRC payload does not have a valid zlib header.");
     return false;
    }

    using (var input = new MemoryStream(decrypted, 2, decrypted.Length - 2))
    using (var deflate = new DeflateStream(input, CompressionMode.Decompress))
    using (var output = new MemoryStream()) {
     var buffer = new byte[4096];
     int read;
     while ((read = deflate.Read(buffer, 0, buffer.Length)) > 0) {
      output.Write(buffer, 0, read);
     }
     plainText = Encoding.UTF8.GetString(output.ToArray());
     return true;
    }
   } catch (Exception ex) {
    error = ex;
    return false;
   }
  }

  public static string EncryptHexForTest(string plainText) {
   byte[] utf8 = Encoding.UTF8.GetBytes(plainText ?? "");
   byte[] zlibBytes;
   using (var ms = new MemoryStream()) {
    ms.WriteByte(0x78);
    ms.WriteByte(0x9C);
    using (var deflate = new DeflateStream(ms, CompressionMode.Compress, true)) {
     deflate.Write(utf8, 0, utf8.Length);
    }

    uint s1 = 1;
    uint s2 = 0;
    for (int i = 0; i < utf8.Length; i++) {
     s1 = (s1 + utf8[i]) % 65521u;
     s2 = (s2 + s1) % 65521u;
    }
    uint adler = (s2 << 16) | s1;
    ms.WriteByte((byte)((adler >> 24) & 0xFF));
    ms.WriteByte((byte)((adler >> 16) & 0xFF));
    ms.WriteByte((byte)((adler >> 8) & 0xFF));
    ms.WriteByte((byte)(adler & 0xFF));

    int rem = (int)(ms.Length % 8);
    if (rem != 0) {
     int pad = 8 - rem;
     for (int i = 0; i < pad; i++) ms.WriteByte(0);
    }
    zlibBytes = ms.ToArray();
   }

   byte[] encrypted;
   using (var des = TripleDES.Create()) {
    des.Mode = CipherMode.ECB;
    des.Padding = PaddingMode.None;
    des.Key = PrimaryKey;
    using (ICryptoTransform encryptor = des.CreateEncryptor()) {
     encrypted = encryptor.TransformFinalBlock(zlibBytes, 0, zlibBytes.Length);
    }
   }

   var hex = new StringBuilder(encrypted.Length * 2);
   for (int i = 0; i < encrypted.Length; i++) {
    hex.Append(encrypted[i].ToString("X2", CultureInfo.InvariantCulture));
   }
   return hex.ToString();
  }

  static string DecodeRawIfHex(string content) {
   if (string.IsNullOrEmpty(content)) return "";
   string trimmed = content.Trim().TrimStart('\uFEFF');
   return LooksLikeHexPayload(trimmed) ? DecryptHex(trimmed) : content;
  }

  static string ExtractQrcBody(string content) {
   if (string.IsNullOrWhiteSpace(content)) return "";
   if (content.IndexOf("LyricContent", StringComparison.OrdinalIgnoreCase) < 0) return content;

   try {
    var xmlDoc = new XmlDocument { XmlResolver = null };
    var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
    using (var sr = new StringReader(content))
    using (var xr = XmlReader.Create(sr, settings)) {
     xmlDoc.Load(xr);
    }
    XmlNodeList nodes = xmlDoc.GetElementsByTagName("Lyric_1");
    for (int i = 0; i < nodes.Count; i++) {
     if (nodes[i] != null && nodes[i].Attributes != null) {
      XmlAttribute attr = nodes[i].Attributes["LyricContent"];
      if (attr != null) return attr.Value ?? "";
     }
    }
    var all = xmlDoc.SelectNodes("//*[@LyricContent]");
    if (all != null) {
     for (int i = 0; i < all.Count; i++) {
      if (all[i] != null && all[i].Attributes != null && all[i].Attributes["LyricContent"] != null) {
       return all[i].Attributes["LyricContent"].Value ?? "";
      }
     }
    }
   } catch (XmlException) {
    // QQ Music QRC XML frequently contains unescaped '&' or '"' inside LyricContent.
   }

   Match m = Regex.Match(content, @"<Lyric_1\b[^>]*\bLyricContent\s*=\s*""([\s\S]*)""\s*/?\s*>", RegexOptions.IgnoreCase);
   if (!m.Success) {
    m = Regex.Match(content, @"\bLyricContent\s*=\s*""([\s\S]*?)""\s*(?:/?>|\s+[A-Za-z_][\w:.-]*\s*=)", RegexOptions.IgnoreCase);
   }
   if (m.Success) {
    return UnescapeXmlEntities(m.Groups[1].Value);
   }
   return content;
  }

  static string UnescapeXmlEntities(string text) {
   if (string.IsNullOrEmpty(text)) return "";
   string decoded = NumericEntityRegex.Replace(text, match => {
    string raw = match.Groups[1].Value;
    int code;
    bool ok = raw.StartsWith("x", StringComparison.OrdinalIgnoreCase)
     ? int.TryParse(raw.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code)
     : int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out code);
    if (!ok || code < 0 || code > 0x10FFFF) return match.Value;
    return char.ConvertFromUtf32(code);
   });
   return decoded
    .Replace("&quot;", "\"")
    .Replace("&apos;", "'")
    .Replace("&lt;", "<")
    .Replace("&gt;", ">")
    .Replace("&amp;", "&");
  }

  public static LyricDocument Parse(string rawContent, string source, string transContent = null, string romContent = null) {
   if (rawContent == null) throw new ArgumentNullException("rawContent");

   string decoded = DecodeRawIfHex(rawContent);
   string body = ExtractQrcBody(decoded);
   var document = new LyricDocument { Source = source ?? "" };

   double offset = 0;
   foreach (Match m in OffsetRegex.Matches(body)) {
    long val;
    if (long.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out val)) {
     offset = val / 1000.0;
    }
   }

   var lines = new List<LyricLine>();
   foreach (string original in body.Replace("\r", "").Split('\n')) {
    string trimmed = original.Trim().TrimStart('\uFEFF');
    if (trimmed.Length == 0) continue;

    Match header = LineHeaderRegex.Match(trimmed);
    if (!header.Success) continue;

    long lineStartMs;
    if (!long.TryParse(header.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out lineStartMs)) continue;
    double lineStartSec = Math.Max(0, lineStartMs / 1000.0 - offset);
    string rest = trimmed.Substring(header.Length);

    MatchCollection wordMatches = WordTokenRegex.Matches(rest);
    if (wordMatches.Count == 0) {
     lines.Add(new LyricLine(lineStartSec, rest.Trim()));
     continue;
    }

    var segments = new List<RawTextSegment>();
    int cursor = 0;
    for (int i = 0; i < wordMatches.Count; i++) {
     Match wm = wordMatches[i];
     string wordText = rest.Substring(cursor, wm.Index - cursor);
     cursor = wm.Index + wm.Length;
     if (wordText.Length == 0) continue;

     long wStartMs, wDurMs;
     long.TryParse(wm.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out wStartMs);
     long.TryParse(wm.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out wDurMs);
     double ws = Math.Max(0, wStartMs / 1000.0 - offset);
     double we = ws + Math.Max(0, wDurMs / 1000.0);
     segments.Add(new RawTextSegment {
      StartSeconds = ws,
      EndSeconds = we,
      Text = wordText,
      IsTimed = true
     });
    }

    if (cursor < rest.Length) {
     segments.Add(new RawTextSegment {
      Text = rest.Substring(cursor),
      IsTimed = false
     });
    }

    string lineText;
    List<LyricWord> candidateWords;
    WordLyricsParsers.BuildTrimmedLineAndWords(segments, out lineText, out candidateWords);
    var line = new LyricLine(lineStartSec, lineText);
    line.Words = WordLyricsParsers.ValidateAndNormalizeWords(lineText, candidateWords);
    lines.Add(line);
   }

   if (lines.Count > 0) {
    document.Lines = lines.OrderBy(l => l.TimestampSeconds).ToList();
    document.IsSynchronized = true;
   }

   LyricDocument transDoc = ParseAuxiliaryQrcOrLrc(transContent);
   LyricDocument romDoc = ParseAuxiliaryQrcOrLrc(romContent);
   WordLyricsParsers.MergeAuxiliaryLines(document, transDoc, romDoc, 0.35);
   return document;
  }

  static LyricDocument ParseAuxiliaryQrcOrLrc(string auxContent) {
   if (string.IsNullOrWhiteSpace(auxContent)) return null;
   string decoded = DecodeRawIfHex(auxContent);
   string body = ExtractQrcBody(decoded);
   if (string.IsNullOrWhiteSpace(body)) return null;
   if (DetectPlainQrcRegex.IsMatch(body) || LineHeaderRegex.IsMatch(body.TrimStart())) {
    return Parse(body, "");
   }
   return UnifiedLyricsFormatDetector.Parse(body, "");
  }
 }

 public static class TtmlParser {
  static readonly Regex MultiWhitespaceRegex = new Regex(@"\s+", RegexOptions.Compiled);

  public static bool LooksLikeTtml(string text) {
   if (string.IsNullOrWhiteSpace(text)) return false;
   string sample = text.TrimStart().TrimStart('\uFEFF');
   if (!sample.StartsWith("<", StringComparison.Ordinal)) return false;
   if (sample.IndexOf("Lyric_1", StringComparison.OrdinalIgnoreCase) >= 0 &&
       sample.IndexOf("LyricContent", StringComparison.OrdinalIgnoreCase) >= 0) {
    return false;
   }
   return sample.IndexOf("http://www.w3.org/ns/ttml", StringComparison.OrdinalIgnoreCase) >= 0 ||
          Regex.IsMatch(sample, @"<tt(\s|>|:)", RegexOptions.IgnoreCase);
  }

  public static LyricDocument Parse(string xmlContent, string source) {
   if (xmlContent == null) throw new ArgumentNullException("xmlContent");
   var document = new LyricDocument { Source = source ?? "" };
   if (string.IsNullOrWhiteSpace(xmlContent)) return document;

   var xmlDoc = new XmlDocument {
    XmlResolver = null,
    PreserveWhitespace = true
   };
   var settings = new XmlReaderSettings {
    DtdProcessing = DtdProcessing.Prohibit,
    XmlResolver = null,
    IgnoreWhitespace = false
   };
   using (var sr = new StringReader(xmlContent))
   using (var xr = XmlReader.Create(sr, settings)) {
    xmlDoc.Load(xr);
   }

   if (xmlDoc.DocumentElement == null) return document;

   XmlElement bodyEl = FindFirstElementByLocalName(xmlDoc.DocumentElement, "body");
   if (bodyEl != null) {
    double bodyDur;
    if (TryParseTtmlTime(GetAttributeValue(bodyEl, "dur"), out bodyDur) && bodyDur > 0) {
     document.DocumentDurationSeconds = bodyDur;
    }
   }

   var declaredAgents = new List<string>();
   string preferredPrimaryAgent = "";
   CollectDeclaredAgents(xmlDoc.DocumentElement, declaredAgents, ref preferredPrimaryAgent);

   var replacementElementsByKey = new Dictionary<string, XmlElement>(StringComparer.OrdinalIgnoreCase);
   var translationTextByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
   var transliterationTextByKey = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
   ParseItunesMetadata(xmlDoc.DocumentElement, replacementElementsByKey, translationTextByKey, transliterationTextByKey);

   var pNodes = new List<XmlElement>();
   CollectParagraphElements(bodyEl ?? xmlDoc.DocumentElement, pNodes);

   var allAgents = new List<string>();
   var allAgentSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
   for (int i = 0; i < declaredAgents.Count; i++) {
    if (allAgentSet.Add(declaredAgents[i])) allAgents.Add(declaredAgents[i]);
   }
   for (int i = 0; i < pNodes.Count; i++) {
    string pAgent = (GetAttributeValue(pNodes[i], "agent") ?? "").Trim();
    if (pAgent.Length > 0 && allAgentSet.Add(pAgent)) allAgents.Add(pAgent);
   }

   string primaryAgentId = preferredPrimaryAgent;
   if (string.IsNullOrEmpty(primaryAgentId) && allAgents.Count > 0) {
    primaryAgentId = allAgents[0];
   }
   document.HasDuetAgents = allAgents.Count >= 2;

   var lines = new List<LyricLine>();
   for (int i = 0; i < pNodes.Count; i++) {
    XmlElement p = pNodes[i];
    double pBegin;
    if (!TryParseTtmlTime(GetAttributeValue(p, "begin"), out pBegin)) continue;

    double pEnd;
    if (!TryParseTtmlTime(GetAttributeValue(p, "end"), out pEnd)) {
     double pDur;
     pEnd = TryParseTtmlTime(GetAttributeValue(p, "dur"), out pDur) ? (pBegin + pDur) : pBegin;
    }
    pEnd = Math.Max(pBegin, pEnd);

    string agentId = (GetAttributeValue(p, "agent") ?? "").Trim();
    string itunesKey = (GetAttributeValue(p, "key") ?? "").Trim();

    var segments = new List<RawTextSegment>();
    var transParts = new List<string>();
    var romParts = new List<string>();
    var bgParts = new List<string>();
    CollectParagraphChildren(p, pBegin, pEnd, segments, transParts, romParts, bgParts);

    string lineText;
    List<LyricWord> candidateWords;
    WordLyricsParsers.BuildTrimmedLineAndWords(segments, out lineText, out candidateWords);
    List<LyricWord> finalWords = WordLyricsParsers.ValidateAndNormalizeWords(lineText, candidateWords);

    XmlElement replacementEl;
    if (itunesKey.Length > 0 && replacementElementsByKey.TryGetValue(itunesKey, out replacementEl) && replacementEl != null) {
     var replSegments = new List<RawTextSegment>();
     var replTransParts = new List<string>();
     var replRomParts = new List<string>();
     var replBgParts = new List<string>();
     CollectParagraphChildren(replacementEl, pBegin, pEnd, replSegments, replTransParts, replRomParts, replBgParts);

     string replText;
     List<LyricWord> replCandidateWords;
     WordLyricsParsers.BuildTrimmedLineAndWords(replSegments, out replText, out replCandidateWords);
     List<LyricWord> replWords = WordLyricsParsers.ValidateAndNormalizeWords(replText, replCandidateWords);
     if (replText.Length > 0) {
      if (replWords.Count > 0) {
       finalWords = replWords;
      } else if (finalWords.Count > 0 && replText.Length == lineText.Length) {
       var remapped = new List<LyricWord>(finalWords.Count);
       for (int w = 0; w < finalWords.Count; w++) {
        LyricWord origW = finalWords[w];
        if (origW.StartCharIndex >= 0 && origW.StartCharIndex + origW.Length <= replText.Length) {
         remapped.Add(new LyricWord(
          origW.StartSeconds,
          origW.EndSeconds,
          replText.Substring(origW.StartCharIndex, origW.Length),
          origW.StartCharIndex,
          origW.Length));
        }
       }
       finalWords = WordLyricsParsers.ValidateAndNormalizeWords(replText, remapped);
      } else {
       finalWords = new List<LyricWord>();
      }
      lineText = replText;
      if (replBgParts.Count > 0) {
       bgParts = replBgParts;
      }
      document.AppliedSimplifiedReplacement = true;
     }
    }

    string translation = string.Join(" ", transParts).Trim();
    string romanization = string.Join(" ", romParts).Trim();
    string backgroundVocals = string.Join(" ", bgParts).Trim();

    if (translation.Length == 0 && itunesKey.Length > 0) {
     string metaTrans;
     if (translationTextByKey.TryGetValue(itunesKey, out metaTrans) && !string.IsNullOrWhiteSpace(metaTrans)) {
      translation = metaTrans;
     }
    }
    if (romanization.Length == 0 && itunesKey.Length > 0) {
     string metaRom;
     if (transliterationTextByKey.TryGetValue(itunesKey, out metaRom) && !string.IsNullOrWhiteSpace(metaRom)) {
      romanization = metaRom;
     }
    }

    if (lineText.Length == 0 && translation.Length == 0 && romanization.Length == 0 && backgroundVocals.Length == 0) {
     continue;
    }

    var line = new LyricLine(pBegin, lineText, translation, romanization);
    line.EndSeconds = pEnd;
    line.AgentId = agentId;
    line.IsSecondaryAgent = document.HasDuetAgents &&
     agentId.Length > 0 &&
     !string.Equals(agentId, primaryAgentId, StringComparison.OrdinalIgnoreCase);
    line.BackgroundVocals = backgroundVocals;
    line.Words = finalWords;
    lines.Add(line);
   }

   if (lines.Count > 0) {
    document.Lines = lines.OrderBy(l => l.TimestampSeconds).ToList();
    document.IsSynchronized = true;
   }

   return document;
  }

  static XmlElement FindFirstElementByLocalName(XmlNode node, string localName) {
   if (node == null) return null;
   var el = node as XmlElement;
   if (el != null && string.Equals(el.LocalName, localName, StringComparison.OrdinalIgnoreCase)) {
    return el;
   }
   for (int i = 0; i < node.ChildNodes.Count; i++) {
    XmlElement found = FindFirstElementByLocalName(node.ChildNodes[i], localName);
    if (found != null) return found;
   }
   return null;
  }

  static void CollectDeclaredAgents(XmlNode node, List<string> declaredAgents, ref string preferredPrimaryAgent) {
   if (node == null) return;
   var el = node as XmlElement;
   if (el != null && string.Equals(el.LocalName, "agent", StringComparison.OrdinalIgnoreCase)) {
    string id = (GetAttributeValue(el, "id") ?? "").Trim();
    if (id.Length > 0) {
     bool exists = false;
     for (int i = 0; i < declaredAgents.Count; i++) {
      if (string.Equals(declaredAgents[i], id, StringComparison.OrdinalIgnoreCase)) {
       exists = true;
       break;
      }
     }
     if (!exists) declaredAgents.Add(id);
     string agentType = (GetAttributeValue(el, "type") ?? "").Trim();
     if (string.IsNullOrEmpty(preferredPrimaryAgent) &&
         (string.IsNullOrEmpty(agentType) || string.Equals(agentType, "person", StringComparison.OrdinalIgnoreCase))) {
      preferredPrimaryAgent = id;
     }
    }
    return;
   }
   for (int i = 0; i < node.ChildNodes.Count; i++) {
    CollectDeclaredAgents(node.ChildNodes[i], declaredAgents, ref preferredPrimaryAgent);
   }
  }

  static int GetSimplifiedReplacementLangRank(string lang) {
   if (string.IsNullOrWhiteSpace(lang)) return int.MaxValue;
   string norm = lang.Trim().Replace('_', '-');
   if (norm.Equals("zh-Hans", StringComparison.OrdinalIgnoreCase) ||
       norm.StartsWith("zh-Hans-", StringComparison.OrdinalIgnoreCase)) {
    return 0;
   }
   if (norm.Equals("zh-CN", StringComparison.OrdinalIgnoreCase)) return 1;
   if (norm.Equals("zh-SG", StringComparison.OrdinalIgnoreCase)) return 2;
   return int.MaxValue;
  }

  static int GetTranslationLangRank(string lang) {
   if (string.IsNullOrWhiteSpace(lang)) return 5;
   string norm = lang.Trim().Replace('_', '-');
   if (norm.Equals("zh-Hans", StringComparison.OrdinalIgnoreCase) ||
       norm.StartsWith("zh-Hans-", StringComparison.OrdinalIgnoreCase)) {
    return 0;
   }
   if (norm.Equals("zh-CN", StringComparison.OrdinalIgnoreCase)) return 1;
   if (norm.Equals("zh-SG", StringComparison.OrdinalIgnoreCase)) return 2;
   if (norm.Equals("zh", StringComparison.OrdinalIgnoreCase) ||
       norm.StartsWith("zh-", StringComparison.OrdinalIgnoreCase)) {
    return 3;
   }
   return 4;
  }

  static void ParseItunesMetadata(
   XmlElement root,
   Dictionary<string, XmlElement> replacementElementsByKey,
   Dictionary<string, string> translationTextByKey,
   Dictionary<string, string> transliterationTextByKey) {

   XmlElement metaEl = FindFirstElementByLocalName(root, "iTunesMetadata");
   if (metaEl == null) return;

   var replacementBlocks = new List<KeyValuePair<int, XmlElement>>();
   var translationBlocks = new List<KeyValuePair<int, XmlElement>>();
   var transliterationBlocks = new List<XmlElement>();

   for (int i = 0; i < metaEl.ChildNodes.Count; i++) {
    var child = metaEl.ChildNodes[i] as XmlElement;
    if (child == null) continue;
    if (string.Equals(child.LocalName, "translations", StringComparison.OrdinalIgnoreCase)) {
     for (int j = 0; j < child.ChildNodes.Count; j++) {
      var tr = child.ChildNodes[j] as XmlElement;
      if (tr == null || !string.Equals(tr.LocalName, "translation", StringComparison.OrdinalIgnoreCase)) continue;
      string type = (GetAttributeValue(tr, "type") ?? "").Trim();
      string lang = (GetAttributeValue(tr, "lang") ?? "").Trim();
      if (string.Equals(type, "replacement", StringComparison.OrdinalIgnoreCase)) {
       int rank = GetSimplifiedReplacementLangRank(lang);
       if (rank < int.MaxValue) {
        replacementBlocks.Add(new KeyValuePair<int, XmlElement>(rank, tr));
       }
      } else {
       translationBlocks.Add(new KeyValuePair<int, XmlElement>(GetTranslationLangRank(lang), tr));
      }
     }
    } else if (string.Equals(child.LocalName, "transliterations", StringComparison.OrdinalIgnoreCase)) {
     for (int j = 0; j < child.ChildNodes.Count; j++) {
      var tl = child.ChildNodes[j] as XmlElement;
      if (tl == null || !string.Equals(tl.LocalName, "transliteration", StringComparison.OrdinalIgnoreCase)) continue;
      transliterationBlocks.Add(tl);
     }
    }
   }

   replacementBlocks.Sort((a, b) => a.Key.CompareTo(b.Key));
   for (int i = 0; i < replacementBlocks.Count; i++) {
    XmlElement block = replacementBlocks[i].Value;
    for (int j = 0; j < block.ChildNodes.Count; j++) {
     var textEl = block.ChildNodes[j] as XmlElement;
     if (textEl == null || !string.Equals(textEl.LocalName, "text", StringComparison.OrdinalIgnoreCase)) continue;
     string forKey = (GetAttributeValue(textEl, "for") ?? "").Trim();
     if (forKey.Length > 0 && !replacementElementsByKey.ContainsKey(forKey)) {
      replacementElementsByKey[forKey] = textEl;
     }
    }
   }

   translationBlocks.Sort((a, b) => a.Key.CompareTo(b.Key));
   for (int i = 0; i < translationBlocks.Count; i++) {
    XmlElement block = translationBlocks[i].Value;
    for (int j = 0; j < block.ChildNodes.Count; j++) {
     var textEl = block.ChildNodes[j] as XmlElement;
     if (textEl == null || !string.Equals(textEl.LocalName, "text", StringComparison.OrdinalIgnoreCase)) continue;
     string forKey = (GetAttributeValue(textEl, "for") ?? "").Trim();
     if (forKey.Length == 0 || translationTextByKey.ContainsKey(forKey)) continue;
     string cleaned = ExtractCleanElementText(textEl, true);
     if (cleaned.Length > 0) translationTextByKey[forKey] = cleaned;
    }
   }

   for (int i = 0; i < transliterationBlocks.Count; i++) {
    XmlElement block = transliterationBlocks[i];
    for (int j = 0; j < block.ChildNodes.Count; j++) {
     var textEl = block.ChildNodes[j] as XmlElement;
     if (textEl == null || !string.Equals(textEl.LocalName, "text", StringComparison.OrdinalIgnoreCase)) continue;
     string forKey = (GetAttributeValue(textEl, "for") ?? "").Trim();
     if (forKey.Length == 0 || transliterationTextByKey.ContainsKey(forKey)) continue;
     string cleaned = ExtractCleanElementText(textEl, true);
     if (cleaned.Length > 0) transliterationTextByKey[forKey] = cleaned;
    }
   }
  }

  static string ExtractCleanElementText(XmlNode node, bool skipAuxRoles) {
   if (node == null) return "";
   var sb = new StringBuilder();
   AppendCleanElementText(node, sb, skipAuxRoles);
   return MultiWhitespaceRegex.Replace(sb.ToString(), " ").Trim();
  }

  static void AppendCleanElementText(XmlNode node, StringBuilder sb, bool skipAuxRoles) {
   for (int i = 0; i < node.ChildNodes.Count; i++) {
    XmlNode child = node.ChildNodes[i];
    if (child.NodeType == XmlNodeType.Text ||
        child.NodeType == XmlNodeType.CDATA ||
        child.NodeType == XmlNodeType.Whitespace ||
        child.NodeType == XmlNodeType.SignificantWhitespace) {
     string val = child.Value ?? "";
     if (val.Length == 0) continue;
     if (string.IsNullOrWhiteSpace(val)) {
      if (val.IndexOf('\n') < 0 && val.IndexOf('\r') < 0) sb.Append(val);
     } else {
      sb.Append(val);
     }
     continue;
    }
    var el = child as XmlElement;
    if (el == null) continue;
    if (string.Equals(el.LocalName, "br", StringComparison.OrdinalIgnoreCase)) {
     sb.Append(' ');
     continue;
    }
    if (skipAuxRoles && string.Equals(el.LocalName, "span", StringComparison.OrdinalIgnoreCase)) {
     string role = GetRoleAttribute(el);
     if (string.Equals(role, "x-translation", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(role, "x-roman", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(role, "x-bg", StringComparison.OrdinalIgnoreCase)) {
      continue;
     }
    }
    AppendCleanElementText(el, sb, skipAuxRoles);
   }
  }

  static void CollectParagraphElements(XmlNode node, List<XmlElement> pNodes) {
   if (node == null) return;
   var el = node as XmlElement;
   if (el != null && string.Equals(el.LocalName, "p", StringComparison.OrdinalIgnoreCase)) {
    pNodes.Add(el);
    return;
   }
   for (int i = 0; i < node.ChildNodes.Count; i++) {
    CollectParagraphElements(node.ChildNodes[i], pNodes);
   }
  }

  static void CollectParagraphChildren(
   XmlNode parent,
   double parentBegin,
   double parentEnd,
   List<RawTextSegment> segments,
   List<string> transParts,
   List<string> romParts,
   List<string> bgParts) {

   for (int i = 0; i < parent.ChildNodes.Count; i++) {
    XmlNode child = parent.ChildNodes[i];
    if (child.NodeType == XmlNodeType.Text ||
        child.NodeType == XmlNodeType.CDATA ||
        child.NodeType == XmlNodeType.Whitespace ||
        child.NodeType == XmlNodeType.SignificantWhitespace) {
     string val = child.Value ?? "";
     if (val.Length == 0) continue;
     if (string.IsNullOrWhiteSpace(val)) {
      // Preserve intentional inline spaces (" ") while ignoring XML pretty-print line breaks.
      if (val.IndexOf('\n') < 0 && val.IndexOf('\r') < 0) {
       segments.Add(new RawTextSegment { Text = val, IsTimed = false });
      }
     } else {
      string collapsed = MultiWhitespaceRegex.Replace(val, " ");
      segments.Add(new RawTextSegment { Text = collapsed, IsTimed = false });
     }
     continue;
    }

    var el = child as XmlElement;
    if (el == null) continue;
    if (!string.Equals(el.LocalName, "span", StringComparison.OrdinalIgnoreCase)) {
     if (string.Equals(el.LocalName, "br", StringComparison.OrdinalIgnoreCase)) {
      segments.Add(new RawTextSegment { Text = " ", IsTimed = false });
     } else {
      CollectParagraphChildren(el, parentBegin, parentEnd, segments, transParts, romParts, bgParts);
     }
     continue;
    }

    string role = GetRoleAttribute(el);
    if (string.Equals(role, "x-translation", StringComparison.OrdinalIgnoreCase)) {
     string t = MultiWhitespaceRegex.Replace(el.InnerText ?? "", " ").Trim();
     if (t.Length > 0) transParts.Add(t);
     continue;
    }
    if (string.Equals(role, "x-roman", StringComparison.OrdinalIgnoreCase)) {
     string r = MultiWhitespaceRegex.Replace(el.InnerText ?? "", " ").Trim();
     if (r.Length > 0) romParts.Add(r);
     continue;
    }
    if (string.Equals(role, "x-bg", StringComparison.OrdinalIgnoreCase)) {
     string bg = ExtractCleanElementText(el, true);
     if (bg.Length > 0) bgParts.Add(bg);
     continue;
    }

    double wStart;
    bool hasBegin = TryParseTtmlTime(GetAttributeValue(el, "begin"), out wStart);
    double wEnd;
    bool hasEnd = TryParseTtmlTime(GetAttributeValue(el, "end"), out wEnd);
    if (!hasEnd && hasBegin) {
     double dur;
     wEnd = TryParseTtmlTime(GetAttributeValue(el, "dur"), out dur) ? (wStart + dur) : parentEnd;
    }
    if (hasBegin) {
     wEnd = Math.Max(wStart, wEnd);
    }

    if (HasChildSpan(el)) {
     double childBegin = hasBegin ? wStart : parentBegin;
     double childEnd = hasBegin ? wEnd : parentEnd;
     CollectParagraphChildren(el, childBegin, childEnd, segments, transParts, romParts, bgParts);
    } else {
     string text = MultiWhitespaceRegex.Replace(el.InnerText ?? "", " ");
     if (text.Length == 0) continue;
     if (hasBegin) {
      segments.Add(new RawTextSegment {
       StartSeconds = wStart,
       EndSeconds = wEnd,
       Text = text,
       IsTimed = true
      });
     } else {
      segments.Add(new RawTextSegment {
       Text = text,
       IsTimed = false
      });
     }
    }
   }
  }

  static bool HasChildSpan(XmlElement el) {
   for (int i = 0; i < el.ChildNodes.Count; i++) {
    var childEl = el.ChildNodes[i] as XmlElement;
    if (childEl != null && string.Equals(childEl.LocalName, "span", StringComparison.OrdinalIgnoreCase)) {
     return true;
    }
   }
   return false;
  }

  static string GetAttributeValue(XmlElement el, string localName) {
   if (el == null || !el.HasAttributes) return null;
   for (int i = 0; i < el.Attributes.Count; i++) {
    XmlAttribute attr = el.Attributes[i];
    if (string.Equals(attr.LocalName, localName, StringComparison.OrdinalIgnoreCase)) {
     return attr.Value;
    }
   }
   return null;
  }

  static string GetRoleAttribute(XmlElement el) {
   if (el == null || !el.HasAttributes) return "";
   for (int i = 0; i < el.Attributes.Count; i++) {
    XmlAttribute attr = el.Attributes[i];
    if (string.Equals(attr.LocalName, "role", StringComparison.OrdinalIgnoreCase)) {
     return (attr.Value ?? "").Trim();
    }
   }
   return "";
  }

  public static bool TryParseTtmlTime(string raw, out double seconds) {
   seconds = 0;
   if (string.IsNullOrWhiteSpace(raw)) return false;
   string s = raw.Trim();

   if (s.EndsWith("ms", StringComparison.OrdinalIgnoreCase)) {
    double ms;
    if (double.TryParse(s.Substring(0, s.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out ms)) {
     seconds = Math.Max(0, ms / 1000.0);
     return true;
    }
    return false;
   }

   if (s.EndsWith("s", StringComparison.OrdinalIgnoreCase)) {
    double sec;
    if (double.TryParse(s.Substring(0, s.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out sec)) {
     seconds = Math.Max(0, sec);
     return true;
    }
    return false;
   }

   string[] parts = s.Split(':');
   if (parts.Length == 1) {
    double sec;
    if (double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out sec)) {
     seconds = Math.Max(0, sec);
     return true;
    }
    return false;
   }

   if (parts.Length == 2) {
    double mm, ss;
    if (double.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out mm) &&
        double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out ss)) {
     seconds = Math.Max(0, mm * 60.0 + ss);
     return true;
    }
    return false;
   }

   if (parts.Length == 3) {
    double hh, mm, ss;
    if (double.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out hh) &&
        double.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out mm) &&
        double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out ss)) {
     seconds = Math.Max(0, hh * 3600.0 + mm * 60.0 + ss);
     return true;
    }
    return false;
   }

   return false;
  }
 }

 public static class UnifiedLyricsFormatDetector {
  public static LyricDocument Parse(string text, string source, string extension = null) {
   if (text == null) throw new ArgumentNullException("text");
   string ext = (extension ?? "").Trim().ToLowerInvariant();
   if (ext == ".ttml" || TtmlParser.LooksLikeTtml(text)) {
    return TtmlParser.Parse(text, source);
   }
   if (ext == ".qrc" || QrcParser.LooksLikeQrc(text)) {
    return QrcParser.Parse(text, source);
   }
   if (ext == ".yrc" || YrcParser.LooksLikeYrc(text)) {
    return YrcParser.Parse(text, source);
   }
   if (ext == ".krc" || KrcParser.LooksLikeKrc(text)) {
    return KrcParser.Parse(text, source);
   }
   return LrcParser.Parse(text, source);
  }
 }
}
