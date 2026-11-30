using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace AMLyrics {
 public static class KrcParser {
  static readonly byte[] XorKey = new byte[] {
   64, 71, 97, 119, 94, 50, 116, 71, 81, 54, 49, 45, 206, 210, 110, 105
  };

  static readonly Regex OffsetRegex = new Regex(@"\[offset:([+-]?\d+)\]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
  static readonly Regex LanguageRegex = new Regex(@"\[language:([A-Za-z0-9+/=\s]+)\]", RegexOptions.IgnoreCase | RegexOptions.Compiled);
  static readonly Regex LineHeaderRegex = new Regex(@"^\s*\[(\d+),(\d+)\]", RegexOptions.Compiled);
  static readonly Regex WordTokenRegex = new Regex(@"<(\d+),(\d+)(?:,\d+)?>", RegexOptions.Compiled);
  static readonly Regex DetectLineRegex = new Regex(@"^\s*\[\d+,\d+\]\s*<\d+,\d+(?:,\d+)?>", RegexOptions.Multiline | RegexOptions.Compiled);
  static readonly Regex MultiWhitespaceRegex = new Regex(@"\s+", RegexOptions.Compiled);

  public static bool LooksLikeBase64Krc(string text) {
   if (string.IsNullOrWhiteSpace(text)) return false;
   string trimmed = text.Trim().TrimStart('\uFEFF');
   if (trimmed.Length < 8) return false;
   if (!trimmed.StartsWith("a3JjM", StringComparison.Ordinal)) return false;
   char c5 = trimmed[5];
   if (!((c5 >= 'Q' && c5 <= 'Z') || (c5 >= 'a' && c5 <= 'f'))) return false;
   for (int i = 0; i < trimmed.Length; i++) {
    char c = trimmed[i];
    if (char.IsWhiteSpace(c)) continue;
    bool valid = (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '+' || c == '/' || c == '=';
    if (!valid) return false;
   }
   return true;
  }

  public static bool LooksLikeKrc(string text) {
   if (string.IsNullOrWhiteSpace(text)) return false;
   if (LooksLikeBase64Krc(text)) return true;
   return DetectLineRegex.IsMatch(text);
  }

  public static string DecryptBase64(string base64) {
   if (string.IsNullOrWhiteSpace(base64)) {
    throw new FormatException("Empty KRC base64 payload.");
   }
   string trimmed = base64.Trim().TrimStart('\uFEFF');
   byte[] rawBytes = Convert.FromBase64String(trimmed);
   return DecryptToText(rawBytes);
  }

  public static string DecryptToText(byte[] rawBytes) {
   if (rawBytes == null || rawBytes.Length <= 4) {
    throw new InvalidDataException("KRC payload is too short.");
   }
   if (rawBytes[0] != 0x6B || rawBytes[1] != 0x72 || rawBytes[2] != 0x63 || rawBytes[3] != 0x31) {
    throw new InvalidDataException("KRC payload does not start with 'krc1' magic.");
   }

   int bodyLen = rawBytes.Length - 4;
   var xored = new byte[bodyLen];
   for (int i = 0; i < bodyLen; i++) {
    xored[i] = (byte)(rawBytes[i + 4] ^ XorKey[i & 15]);
   }

   byte[] decompressed = null;
   Exception zlibError = null;
   if (bodyLen >= 3 && IsZlibHeader(xored[0], xored[1])) {
    if (!TryInflate(xored, 2, bodyLen - 2, out decompressed, out zlibError)) {
     decompressed = null;
    }
   }

   if (decompressed == null) {
    Exception rawError;
    if (!TryInflate(xored, 0, bodyLen, out decompressed, out rawError)) {
     throw new InvalidDataException("Failed to decompress KRC payload.", zlibError ?? rawError);
    }
   }

   string text = Encoding.UTF8.GetString(decompressed);
   if (text.Length > 0 && text[0] == '\uFEFF') {
    text = text.Substring(1);
   }
   return text;
  }

  static bool IsZlibHeader(byte cmf, byte flg) {
   if ((cmf & 0x0F) != 8) return false;
   int check = (cmf << 8) | flg;
   return (check % 31) == 0;
  }

  static bool TryInflate(byte[] data, int offset, int count, out byte[] result, out Exception error) {
   result = null;
   error = null;
   if (count <= 0) {
    error = new InvalidDataException("Empty compressed KRC stream.");
    return false;
   }
   try {
    using (var input = new MemoryStream(data, offset, count, false))
    using (var deflate = new DeflateStream(input, CompressionMode.Decompress))
    using (var output = new MemoryStream()) {
     var buffer = new byte[4096];
     int read;
     while ((read = deflate.Read(buffer, 0, buffer.Length)) > 0) {
      output.Write(buffer, 0, read);
     }
     result = output.ToArray();
     return true;
    }
   } catch (Exception ex) {
    error = ex;
    return false;
   }
  }

  public static string EncryptBase64ForTest(string plainText) {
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
    zlibBytes = ms.ToArray();
   }

   var raw = new byte[4 + zlibBytes.Length];
   raw[0] = 0x6B;
   raw[1] = 0x72;
   raw[2] = 0x63;
   raw[3] = 0x31;
   for (int i = 0; i < zlibBytes.Length; i++) {
    raw[4 + i] = (byte)(zlibBytes[i] ^ XorKey[i & 15]);
   }
   return Convert.ToBase64String(raw);
  }

  static void ParseLanguageMetadata(string krcText, out List<string> translations, out List<string> romanizations) {
   translations = null;
   romanizations = null;
   Match langMatch = LanguageRegex.Match(krcText);
   if (!langMatch.Success) return;

   string b64 = langMatch.Groups[1].Value.Trim();
   if (b64.Length == 0) return;

   string json;
   try {
    byte[] bytes = Convert.FromBase64String(b64);
    json = Encoding.UTF8.GetString(bytes);
    if (json.Length > 0 && json[0] == '\uFEFF') json = json.Substring(1);
   } catch (FormatException) {
    return;
   }

   Dictionary<string, object> root;
   try {
    var serializer = new System.Web.Script.Serialization.JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 };
    root = serializer.DeserializeObject(json) as Dictionary<string, object>;
   } catch (Exception) {
    return;
   }
   if (root == null) return;

   object[] contentArr = ReadJsonArray(root, "content");
   if (contentArr == null || contentArr.Length == 0) return;

   for (int i = 0; i < contentArr.Length; i++) {
    var entry = contentArr[i] as Dictionary<string, object>;
    if (entry == null) continue;
    long type = ReadJsonLong(entry, "type");
    object[] lyricContent = ReadJsonArray(entry, "lyricContent");
    if (lyricContent == null || lyricContent.Length == 0) continue;

    var parsedLines = new List<string>(lyricContent.Length);
    for (int j = 0; j < lyricContent.Length; j++) {
     object item = lyricContent[j];
     string lineText = ExtractLanguageLineText(item, type == 0);
     parsedLines.Add(lineText);
    }

    if (type == 1 && translations == null) {
     translations = parsedLines;
    } else if (type == 0 && romanizations == null) {
     romanizations = parsedLines;
    }
   }
  }

   static object[] ReadJsonArray(Dictionary<string, object> dict, string key) {
    if (dict == null) return null;
    object val;
    if (!dict.TryGetValue(key, out val)) return null;
    var arr = val as object[];
    if (arr != null) return arr;
    var list = val as System.Collections.ArrayList;
    return list != null ? list.ToArray() : null;
   }

   static long ReadJsonLong(Dictionary<string, object> dict, string key) {
    if (dict == null) return 0;
    object val;
    if (!dict.TryGetValue(key, out val) || val == null) return 0;
    try { return Convert.ToInt64(val, CultureInfo.InvariantCulture); } catch (Exception) { return 0; }
   }

   static string ExtractLanguageLineText(object item, bool joinWithSpace) {
   if (item == null) return "";
   var str = item as string;
   if (str != null) {
    return MultiWhitespaceRegex.Replace(str, " ").Trim();
   }

   object[] arr = item as object[];
   if (arr == null) {
    var list = item as System.Collections.ArrayList;
    if (list != null) arr = list.ToArray();
   }
   if (arr == null || arr.Length == 0) return "";

   var parts = new List<string>(arr.Length);
   for (int i = 0; i < arr.Length; i++) {
    if (arr[i] == null) continue;
    string piece = Convert.ToString(arr[i], CultureInfo.InvariantCulture) ?? "";
    if (joinWithSpace) {
     piece = piece.Trim();
     if (piece.Length > 0) parts.Add(piece);
    } else {
     if (piece.Length > 0) parts.Add(piece);
    }
   }

   string joined = joinWithSpace ? string.Join(" ", parts) : string.Join("", parts);
   return MultiWhitespaceRegex.Replace(joined, " ").Trim();
  }

  static void AttachLanguageLines(List<LyricLine> timedLines, List<string> auxLines, bool isTranslation) {
   if (timedLines == null || timedLines.Count == 0 || auxLines == null || auxLines.Count == 0) return;

   if (auxLines.Count == timedLines.Count) {
    for (int i = 0; i < timedLines.Count; i++) {
     ApplyAuxText(timedLines[i], auxLines[i], isTranslation);
    }
    return;
   }

   var nonEmptyLines = new List<LyricLine>();
   for (int i = 0; i < timedLines.Count; i++) {
    if (timedLines[i] != null && !string.IsNullOrWhiteSpace(timedLines[i].Text)) {
     nonEmptyLines.Add(timedLines[i]);
    }
   }

   if (auxLines.Count == nonEmptyLines.Count) {
    for (int i = 0; i < nonEmptyLines.Count; i++) {
     ApplyAuxText(nonEmptyLines[i], auxLines[i], isTranslation);
    }
    return;
   }

   var nonEmptyAux = new List<string>();
   for (int i = 0; i < auxLines.Count; i++) {
    if (!string.IsNullOrWhiteSpace(auxLines[i])) {
     nonEmptyAux.Add(auxLines[i]);
    }
   }
   if (nonEmptyAux.Count == nonEmptyLines.Count) {
    for (int i = 0; i < nonEmptyLines.Count; i++) {
     ApplyAuxText(nonEmptyLines[i], nonEmptyAux[i], isTranslation);
    }
   }
  }

  static void ApplyAuxText(LyricLine line, string text, bool isTranslation) {
   if (line == null || string.IsNullOrWhiteSpace(text)) return;
   if (isTranslation) {
    if (string.IsNullOrWhiteSpace(line.Translation)) line.Translation = text.Trim();
   } else {
    if (string.IsNullOrWhiteSpace(line.Romanization)) line.Romanization = text.Trim();
   }
  }

  public static LyricDocument Parse(string krcText, string source = "") {
   if (krcText == null) throw new ArgumentNullException("krcText");

   string decoded = LooksLikeBase64Krc(krcText) ? DecryptBase64(krcText) : krcText;
   var document = new LyricDocument { Source = source ?? "" };
   if (string.IsNullOrWhiteSpace(decoded)) return document;

   double offset = 0;
   foreach (Match m in OffsetRegex.Matches(decoded)) {
    long val;
    if (long.TryParse(m.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out val)) {
     offset = val / 1000.0;
    }
   }

   List<string> translations;
   List<string> romanizations;
   ParseLanguageMetadata(decoded, out translations, out romanizations);

   var timedLines = new List<LyricLine>();
   foreach (string original in decoded.Replace("\r", "").Split('\n')) {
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
     timedLines.Add(new LyricLine(lineStartSec, rest.Trim()));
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

     long wOffsetMs, wDurMs;
     long.TryParse(wm.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out wOffsetMs);
     long.TryParse(wm.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out wDurMs);
     double ws = Math.Max(0, (lineStartMs + wOffsetMs) / 1000.0 - offset);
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
    timedLines.Add(line);
   }

   AttachLanguageLines(timedLines, translations, true);
   AttachLanguageLines(timedLines, romanizations, false);

   var finalLines = new List<LyricLine>();
   for (int i = 0; i < timedLines.Count; i++) {
    LyricLine line = timedLines[i];
    if (line == null) continue;
    if (string.IsNullOrWhiteSpace(line.Text) &&
        string.IsNullOrWhiteSpace(line.Translation) &&
        string.IsNullOrWhiteSpace(line.Romanization)) {
     continue;
    }
    finalLines.Add(line);
   }

   if (finalLines.Count > 0) {
    document.Lines = finalLines.OrderBy(l => l.TimestampSeconds).ToList();
    document.IsSynchronized = true;
   }

   return document;
  }
 }
}
