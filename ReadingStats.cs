using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class RecentBookStat
{
    public string BookId;
    public string Title;
    public string Author;
    public string CoverUrl;
    public long Seconds = -1;
    public int Progress = -1;
    public DateTime LastRead;
}

internal sealed class ReadingStatsSnapshot
{
    public int Year;
    public long TotalSeconds;
    public long AverageSeconds;
    public int ReadDays;
    public readonly Dictionary<DateTime, int> DailySeconds = new Dictionary<DateTime, int>();
    public readonly List<RecentBookStat> RecentBooks = new List<RecentBookStat>();
}

internal sealed class WeReadApiException : Exception
{
    public WeReadApiException(string message) : base(message) { }
}

internal static class SimpleJson
{
    public static object Parse(string text)
    {
        if (text == null) throw new FormatException("JSON 内容为空。");
        var parser = new Parser(text);
        object value = parser.ParseValue();
        parser.SkipWhitespace();
        if (!parser.AtEnd) throw new FormatException("JSON 末尾存在多余内容。");
        return value;
    }

    public static Dictionary<string, object> AsObject(object value)
    {
        return value as Dictionary<string, object>;
    }

    public static List<object> AsArray(object value)
    {
        return value as List<object>;
    }

    public static Dictionary<string, object> Object(Dictionary<string, object> value, string name)
    {
        object item;
        if (value == null || !value.TryGetValue(name, out item)) return null;
        return item as Dictionary<string, object>;
    }

    public static List<object> Array(Dictionary<string, object> value, string name)
    {
        object item;
        if (value == null || !value.TryGetValue(name, out item)) return null;
        return item as List<object>;
    }

    public static string Text(Dictionary<string, object> value, string name)
    {
        object item;
        if (value == null || !value.TryGetValue(name, out item) || item == null) return null;
        var text = item as string;
        if (text != null) return text;
        if (item is long) return ((long)item).ToString(CultureInfo.InvariantCulture);
        if (item is double) return ((double)item).ToString("R", CultureInfo.InvariantCulture);
        return Convert.ToString(item, CultureInfo.InvariantCulture);
    }

    public static long Number(Dictionary<string, object> value, string name, long fallback)
    {
        object item;
        if (value == null || !value.TryGetValue(name, out item) || item == null) return fallback;
        return NumberValue(item, fallback);
    }

    public static long NumberValue(object item, long fallback)
    {
        if (item is long) return (long)item;
        if (item is int) return (int)item;
        if (item is double)
        {
            double number = (double)item;
            if (double.IsNaN(number) || double.IsInfinity(number)) return fallback;
            return (long)number;
        }
        string text = item as string;
        if (text != null)
        {
            long parsed;
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed)) return parsed;
            double number;
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out number)) return (long)number;
        }
        return fallback;
    }

    public static string Serialize(object value)
    {
        var builder = new StringBuilder();
        WriteValue(builder, value);
        return builder.ToString();
    }

    private static void WriteValue(StringBuilder builder, object value)
    {
        if (value == null)
        {
            builder.Append("null");
            return;
        }
        string text = value as string;
        if (text != null)
        {
            WriteString(builder, text);
            return;
        }
        if (value is bool)
        {
            builder.Append((bool)value ? "true" : "false");
            return;
        }
        if (value is long || value is int || value is short || value is byte)
        {
            builder.Append(Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
            return;
        }
        if (value is double || value is float || value is decimal)
        {
            builder.Append(Convert.ToDouble(value, CultureInfo.InvariantCulture).ToString("R", CultureInfo.InvariantCulture));
            return;
        }
        var map = value as IDictionary<string, object>;
        if (map != null)
        {
            builder.Append('{');
            bool first = true;
            foreach (var pair in map)
            {
                if (!first) builder.Append(',');
                first = false;
                WriteString(builder, pair.Key);
                builder.Append(':');
                WriteValue(builder, pair.Value);
            }
            builder.Append('}');
            return;
        }
        var list = value as IEnumerable<object>;
        if (list != null)
        {
            builder.Append('[');
            bool first = true;
            foreach (object item in list)
            {
                if (!first) builder.Append(',');
                first = false;
                WriteValue(builder, item);
            }
            builder.Append(']');
            return;
        }
        throw new ArgumentException("无法序列化的 JSON 值。");
    }

    private static void WriteString(StringBuilder builder, string text)
    {
        builder.Append('"');
        foreach (char character in text)
        {
            switch (character)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (character < 32)
                        builder.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                    else
                        builder.Append(character);
                    break;
            }
        }
        builder.Append('"');
    }

    private sealed class Parser
    {
        private const int MaximumDepth = 96;
        private readonly string text;
        private int index;
        private int depth;

        public Parser(string text)
        {
            this.text = text;
        }

        public bool AtEnd { get { return index >= text.Length; } }

        public void SkipWhitespace()
        {
            while (index < text.Length && char.IsWhiteSpace(text[index])) index++;
        }

        public object ParseValue()
        {
            SkipWhitespace();
            if (index >= text.Length) throw new FormatException("JSON 意外结束。");
            char current = text[index];
            switch (current)
            {
                case '{': return ParseObject();
                case '[': return ParseArray();
                case '"': return ParseString();
                case 't': Expect("true"); return true;
                case 'f': Expect("false"); return false;
                case 'n': Expect("null"); return null;
                default: return ParseNumber();
            }
        }

        private Dictionary<string, object> ParseObject()
        {
            Enter();
            index++;
            var result = new Dictionary<string, object>(StringComparer.Ordinal);
            SkipWhitespace();
            if (Peek('}'))
            {
                index++;
                Leave();
                return result;
            }
            while (true)
            {
                SkipWhitespace();
                if (!Peek('"')) throw new FormatException("JSON 对象的键必须是字符串。");
                string key = ParseString();
                SkipWhitespace();
                if (!Peek(':')) throw new FormatException("JSON 对象缺少冒号。");
                index++;
                result[key] = ParseValue();
                SkipWhitespace();
                if (Peek(',')) { index++; continue; }
                if (Peek('}')) { index++; break; }
                throw new FormatException("JSON 对象缺少逗号或右括号。");
            }
            Leave();
            return result;
        }

        private List<object> ParseArray()
        {
            Enter();
            index++;
            var result = new List<object>();
            SkipWhitespace();
            if (Peek(']'))
            {
                index++;
                Leave();
                return result;
            }
            while (true)
            {
                result.Add(ParseValue());
                SkipWhitespace();
                if (Peek(',')) { index++; continue; }
                if (Peek(']')) { index++; break; }
                throw new FormatException("JSON 数组缺少逗号或右括号。");
            }
            Leave();
            return result;
        }

        private string ParseString()
        {
            index++;
            var builder = new StringBuilder();
            while (index < text.Length)
            {
                char current = text[index++];
                if (current == '"') return builder.ToString();
                if (current != '\\')
                {
                    builder.Append(current);
                    continue;
                }
                if (index >= text.Length) throw new FormatException("JSON 字符串意外结束。");
                char escaped = text[index++];
                switch (escaped)
                {
                    case '"': builder.Append('"'); break;
                    case '\\': builder.Append('\\'); break;
                    case '/': builder.Append('/'); break;
                    case 'b': builder.Append('\b'); break;
                    case 'f': builder.Append('\f'); break;
                    case 'n': builder.Append('\n'); break;
                    case 'r': builder.Append('\r'); break;
                    case 't': builder.Append('\t'); break;
                    case 'u':
                        if (index + 4 > text.Length) throw new FormatException("JSON Unicode 转义不完整。");
                        int code;
                        if (!int.TryParse(text.Substring(index, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                            throw new FormatException("JSON Unicode 转义无效。");
                        builder.Append((char)code);
                        index += 4;
                        break;
                    default: throw new FormatException("JSON 字符串包含无效转义。");
                }
            }
            throw new FormatException("JSON 字符串缺少结束引号。");
        }

        private object ParseNumber()
        {
            int start = index;
            if (Peek('-')) index++;
            while (index < text.Length && (char.IsDigit(text[index]) || text[index] == '.' ||
                text[index] == 'e' || text[index] == 'E' || text[index] == '+' || text[index] == '-'))
                index++;
            if (index == start) throw new FormatException("JSON 数字无效。");
            string token = text.Substring(start, index - start);
            if (token.IndexOf('.') < 0 && token.IndexOf('e') < 0 && token.IndexOf('E') < 0)
            {
                long integer;
                if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out integer)) return integer;
            }
            double number;
            if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                throw new FormatException("JSON 数字无效。");
            return number;
        }

        private void Expect(string literal)
        {
            if (index + literal.Length > text.Length ||
                string.CompareOrdinal(text, index, literal, 0, literal.Length) != 0)
                throw new FormatException("JSON 字面量无效。");
            index += literal.Length;
        }

        private bool Peek(char expected)
        {
            return index < text.Length && text[index] == expected;
        }

        private void Enter()
        {
            depth++;
            if (depth > MaximumDepth) throw new FormatException("JSON 嵌套层级过深。");
        }

        private void Leave()
        {
            depth--;
        }
    }
}

internal static class WeReadApi
{
    private const string Gateway = "https://i.weread.qq.com/api/agent/gateway";
    private const string SkillVersion = "1.0.6";
    private static bool securityPrepared;

    public static Dictionary<string, object> Call(string apiKey, string apiName, Dictionary<string, object> parameters)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            throw new WeReadApiException("尚未填写微信读书 API Key。");
        string key = apiKey.Trim();
        if (key.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            key = key.Substring(7).Trim();
        PrepareSecurity();
        var body = new Dictionary<string, object>(StringComparer.Ordinal);
        body["api_name"] = apiName;
        body["skill_version"] = SkillVersion;
        if (parameters != null)
        {
            foreach (var pair in parameters)
                body[pair.Key] = pair.Value;
        }

        HttpWebResponse response = null;
        string responseText;
        try
        {
            var request = (HttpWebRequest)WebRequest.Create(Gateway);
            request.Method = "POST";
            request.ContentType = "application/json; charset=utf-8";
            request.Accept = "application/json";
            request.UserAgent = "ReadingDesk/1.0";
            request.Timeout = 20000;
            request.ReadWriteTimeout = 20000;
            request.KeepAlive = true;
            request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
            request.Headers.Add("Authorization", "Bearer " + key);
            byte[] payload = Encoding.UTF8.GetBytes(SimpleJson.Serialize(body));
            request.ContentLength = payload.Length;
            using (var stream = request.GetRequestStream())
                stream.Write(payload, 0, payload.Length);

            response = (HttpWebResponse)request.GetResponse();
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                responseText = reader.ReadToEnd();
            if (response.StatusCode != HttpStatusCode.OK)
                throw new WeReadApiException("微信读书接口返回 HTTP " + (int)response.StatusCode + "。");
        }
        catch (WebException error)
        {
            response = error.Response as HttpWebResponse;
            string errorBody = null;
            if (response != null)
            {
                try
                {
                    using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                        errorBody = reader.ReadToEnd();
                }
                catch (IOException) { }
                if (response.StatusCode == HttpStatusCode.Unauthorized || response.StatusCode == HttpStatusCode.Forbidden)
                    throw new WeReadApiException("微信读书 API Key 无效或已过期，请重新填写。");
            }
            string message = ReadErrorMessage(errorBody);
            if (error.Status == WebExceptionStatus.Timeout)
                message = "连接微信读书超时，请稍后重试。";
            else if (response == null && string.IsNullOrEmpty(message))
                message = "无法连接微信读书，请检查网络后重试。";
            throw new WeReadApiException(string.IsNullOrEmpty(message) ? "微信读书接口请求失败。" : message);
        }
        finally
        {
            if (response != null) response.Close();
        }

        object parsed;
        try { parsed = SimpleJson.Parse(responseText); }
        catch (FormatException) { throw new WeReadApiException("微信读书返回的数据无法解析。"); }
        return Unwrap(parsed);
    }

    public static byte[] DownloadImage(string address)
    {
        Uri uri;
        if (!Uri.TryCreate(address, UriKind.Absolute, out uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
            return null;
        PrepareSecurity();
        try
        {
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.Method = "GET";
            request.Timeout = 10000;
            request.ReadWriteTimeout = 10000;
            request.UserAgent = "ReadingDesk/1.0";
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var input = response.GetResponseStream())
            using (var output = new MemoryStream())
            {
                var buffer = new byte[16384];
                int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (output.Length + read > 4 * 1024 * 1024) break;
                    output.Write(buffer, 0, read);
                }
                return output.ToArray();
            }
        }
        catch (WebException) { return null; }
        catch (IOException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    private static void PrepareSecurity()
    {
        if (securityPrepared) return;
        securityPrepared = true;
        try
        {
            ServicePointManager.SecurityProtocol =
                (SecurityProtocolType)3072 | (SecurityProtocolType)192;
        }
        catch (NotSupportedException) { }
        catch (InvalidOperationException) { }
    }

    private static Dictionary<string, object> Unwrap(object parsed)
    {
        var root = SimpleJson.AsObject(parsed);
        if (root == null)
            throw new WeReadApiException("微信读书返回了无法识别的数据。");
        var error = SimpleJson.Object(root, "error");
        if (error != null)
        {
            string type = SimpleJson.Text(error, "type");
            string message = SimpleJson.Text(error, "message");
            if (type == "missing_auth")
                message = "微信读书 API Key 无效，请重新填写。";
            throw new WeReadApiException(string.IsNullOrEmpty(message) ? "微信读书接口返回错误。" : message);
        }
        long errcode = SimpleJson.Number(root, "errcode", 0);
        if (errcode == -2010 || errcode == -2012)
            throw new WeReadApiException("微信读书 API Key 无效或已过期，请重新填写。");
        if (errcode != 0)
        {
            string message = SimpleJson.Text(root, "errmsg") ?? SimpleJson.Text(root, "message");
            throw new WeReadApiException(string.IsNullOrEmpty(message) ? "微信读书接口返回错误。" : message);
        }
        var data = SimpleJson.Object(root, "data");
        if (data != null) return data;
        var upgrade = SimpleJson.Object(root, "upgrade_info");
        if (upgrade != null)
            throw new WeReadApiException(SimpleJson.Text(upgrade, "message") ?? "微信读书 Skill 需要升级。");
        return root;
    }

    private static string ReadErrorMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            var root = SimpleJson.AsObject(SimpleJson.Parse(body));
            if (root == null) return null;
            var error = SimpleJson.Object(root, "error");
            string message = error == null ? null : SimpleJson.Text(error, "message");
            if (string.IsNullOrEmpty(message)) message = SimpleJson.Text(root, "errmsg");
            if (string.IsNullOrEmpty(message)) message = SimpleJson.Text(root, "message");
            return message;
        }
        catch (FormatException) { return null; }
    }
}

internal sealed class WeReadStatsService
{
    private static readonly DateTime UnixEpoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public ReadingStatsSnapshot Load(string apiKey, int year)
    {
        var result = new ReadingStatsSnapshot { Year = year };
        var yearly = WeReadApi.Call(apiKey, "/readdata/detail", new Dictionary<string, object>
        {
            { "mode", "annually" },
            { "baseTime", BaseTime(year) }
        });
        result.TotalSeconds = SimpleJson.Number(yearly, "totalReadTime", 0);
        result.AverageSeconds = SimpleJson.Number(yearly, "dayAverageReadTime", 0);
        result.ReadDays = (int)SimpleJson.Number(yearly, "readDays", 0);
        MergeDaily(yearly, year, result.DailySeconds, 300);
        if (result.DailySeconds.Count == 0)
            LoadMonthly(apiKey, year, result.DailySeconds);
        if (result.TotalSeconds <= 0)
            result.TotalSeconds = result.DailySeconds.Values.Aggregate(0L, (total, value) => total + value);
        if (result.ReadDays <= 0)
            result.ReadDays = result.DailySeconds.Count(pair => pair.Value >= 60);
        try { LoadRecentBooks(apiKey, result.RecentBooks); }
        catch (WeReadApiException) { result.RecentBooks.Clear(); }
        return result;
    }

    private static long BaseTime(int year)
    {
        if (year == DateTime.Now.Year) return 0;
        return ToUnix(new DateTime(year, 6, 1, 12, 0, 0, DateTimeKind.Local));
    }

    private static void LoadMonthly(string apiKey, int year, Dictionary<DateTime, int> target)
    {
        int lastMonth = year == DateTime.Now.Year ? DateTime.Now.Month : 12;
        for (int month = 1; month <= lastMonth; month++)
        {
            try
            {
                var monthly = WeReadApi.Call(apiKey, "/readdata/detail", new Dictionary<string, object>
                {
                    { "mode", "monthly" },
                    { "baseTime", ToUnix(new DateTime(year, month, 1, 12, 0, 0, DateTimeKind.Local)) }
                });
                MergeDaily(monthly, year, target, 0);
            }
            catch (WeReadApiException) { }
            Thread.Sleep(60);
        }
    }

    private static void MergeDaily(Dictionary<string, object> data, int year,
        Dictionary<DateTime, int> target, int minimumBuckets)
    {
        if (data == null) return;
        object daily;
        if (data.TryGetValue("dailyReadTimes", out daily))
        {
            var map = daily as Dictionary<string, object>;
            if (map != null && map.Count > 0)
            {
                MergeMap(map, year, target, 0);
                return;
            }
        }
        object times;
        if (data.TryGetValue("readTimes", out times))
        {
            var map = times as Dictionary<string, object>;
            if (map != null) MergeMap(map, year, target, minimumBuckets);
        }
    }

    private static void MergeMap(Dictionary<string, object> map, int year,
        Dictionary<DateTime, int> target, int minimumBuckets)
    {
        if (map == null || map.Count < minimumBuckets) return;
        foreach (var pair in map)
        {
            DateTime date;
            if (!TryDate(pair.Key, out date) || date.Year != year) continue;
            long seconds = SimpleJson.NumberValue(pair.Value, 0);
            if (seconds <= 0) continue;
            int existing;
            target.TryGetValue(date, out existing);
            long total = existing + seconds;
            target[date] = total > int.MaxValue ? int.MaxValue : (int)total;
        }
    }

    private static bool TryDate(string key, out DateTime localDate)
    {
        localDate = default(DateTime);
        long raw;
        if (long.TryParse(key, NumberStyles.Integer, CultureInfo.InvariantCulture, out raw))
        {
            if (raw > 100000000000L) raw /= 1000;
            if (raw <= 0) return false;
            // 统计明细按北京时间归日，避免机器时区不同导致热点图错位。
            localDate = UnixEpoch.AddSeconds(raw).AddHours(8).Date;
            return true;
        }
        DateTime parsed;
        if (DateTime.TryParse(key, CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed) ||
            DateTime.TryParse(key, CultureInfo.CurrentCulture, DateTimeStyles.None, out parsed))
        {
            localDate = parsed.Date;
            return true;
        }
        return false;
    }

    private static void LoadRecentBooks(string apiKey, List<RecentBookStat> target)
    {
        var shelf = WeReadApi.Call(apiKey, "/shelf/sync", new Dictionary<string, object>());
        var books = SimpleJson.Array(shelf, "books");
        if (books == null) return;
        var candidates = new List<RecentBookStat>();
        foreach (object item in books)
        {
            var book = SimpleJson.AsObject(item);
            if (book == null) continue;
            string bookId = SimpleJson.Text(book, "bookId");
            if (string.IsNullOrEmpty(bookId)) continue;
            long updated = SimpleJson.Number(book, "readUpdateTime", 0);
            if (updated > 100000000000L) updated /= 1000;
            if (updated <= 0) continue;
            var entry = new RecentBookStat
            {
                BookId = bookId,
                Title = SimpleJson.Text(book, "title"),
                Author = SimpleJson.Text(book, "author"),
                CoverUrl = SimpleJson.Text(book, "cover"),
                LastRead = FromUnix(updated)
            };
            if (string.IsNullOrEmpty(entry.Title)) entry.Title = "未命名书籍";
            candidates.Add(entry);
        }
        candidates.Sort((left, right) => right.LastRead.CompareTo(left.LastRead));
        int count = Math.Min(5, candidates.Count);
        for (int index = 0; index < count; index++)
        {
            var entry = candidates[index];
            try
            {
                var progress = WeReadApi.Call(apiKey, "/book/getprogress",
                    new Dictionary<string, object> { { "bookId", entry.BookId } });
                var book = SimpleJson.Object(progress, "book") ?? progress;
                entry.Seconds = SimpleJson.Number(book, "recordReadingTime", 0);
                entry.Progress = (int)SimpleJson.Number(book, "progress", -1);
            }
            catch (WeReadApiException) { entry.Seconds = -1; }
            target.Add(entry);
            Thread.Sleep(50);
        }
    }

    private static long ToUnix(DateTime local)
    {
        return (long)(local.ToUniversalTime() - UnixEpoch).TotalSeconds;
    }

    private static DateTime FromUnix(long seconds)
    {
        return UnixEpoch.AddSeconds(seconds).ToLocalTime();
    }
}

internal static class ReadingStatsFormat
{
    public static string Duration(long seconds)
    {
        if (seconds <= 0) return "0 分钟";
        long minutes = Math.Max(1, (seconds + 30) / 60);
        long hours = minutes / 60;
        minutes %= 60;
        if (hours >= 100)
            return hours.ToString(CultureInfo.InvariantCulture) + " 小时";
        if (hours > 0)
            return minutes > 0
                ? string.Format(CultureInfo.InvariantCulture, "{0} 小时 {1} 分", hours, minutes)
                : string.Format(CultureInfo.InvariantCulture, "{0} 小时", hours);
        return string.Format(CultureInfo.InvariantCulture, "{0} 分钟", minutes);
    }

    public static string RelativeDay(DateTime date)
    {
        int days = (DateTime.Today - date.Date).Days;
        if (days <= 0) return "今天";
        if (days == 1) return "昨天";
        if (days < 7) return days.ToString(CultureInfo.InvariantCulture) + " 天前";
        if (days < 30) return (days / 7).ToString(CultureInfo.InvariantCulture) + " 周前";
        return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }
}

internal sealed class StatsOverview : Control
{
    private static readonly Font CaptionFont = new Font("Microsoft YaHei UI", 8.5f);
    private static readonly Font ValueFont = new Font("Microsoft YaHei UI", 17f, FontStyle.Bold);
    private static readonly Font ValueSmallFont = new Font("Microsoft YaHei UI", 13f, FontStyle.Bold);
    private long totalSeconds;
    private long averageSeconds;
    private int readDays;

    public StatsOverview()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = ReaderTheme.Paper;
        AccessibleName = "阅读统计概览";
    }

    public void SetStats(long total, long average, int days)
    {
        totalSeconds = total;
        averageSeconds = average;
        readDays = days;
        Invalidate();
    }

    public int HeightForWidth(int width)
    {
        return width < U(520) ? U(272) : U(112);
    }

    private int U(int value)
    {
        return ReaderDpi.S(this, value);
    }

    protected override void OnPaint(PaintEventArgs args)
    {
        var graphics = args.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var card = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
        using (var shape = ReaderTheme.Rounded(card, U(12)))
        using (var fill = new SolidBrush(ReaderTheme.Card))
        using (var pen = new Pen(ReaderTheme.Rule))
        {
            graphics.FillPath(fill, shape);
            graphics.DrawPath(pen, shape);
        }

        int padding = Width < U(520) ? U(22) : U(28);
        string[] captions = { "年度阅读时长", "阅读天数", "自然日均" };
        string[] values =
        {
            ReadingStatsFormat.Duration(totalSeconds),
            readDays.ToString(CultureInfo.InvariantCulture) + " 天",
            ReadingStatsFormat.Duration(averageSeconds)
        };
        Color[] colors = { ReaderTheme.AccentText, ReaderTheme.Ink, ReaderTheme.Ink };
        if (Width < U(520))
        {
            int rowHeight = Math.Max(1, (Height - U(10)) / 3);
            for (int index = 0; index < 3; index++)
            {
                int top = U(5) + index * rowHeight;
                if (index > 0)
                {
                    using (var pen = new Pen(ReaderTheme.Rule))
                        graphics.DrawLine(pen, padding, top, Width - padding, top);
                }
                DrawRow(graphics, padding, top, Math.Max(1, Width - padding * 2),
                    captions[index], values[index], colors[index]);
            }
            return;
        }

        int columnWidth = Math.Max(1, (Width - padding * 2) / 3);
        for (int index = 0; index < 3; index++)
        {
            DrawColumn(graphics, padding + columnWidth * index, columnWidth,
                captions[index], values[index], colors[index]);
        }
        using (var pen = new Pen(ReaderTheme.Rule))
        {
            graphics.DrawLine(pen, padding + columnWidth, U(28), padding + columnWidth, Height - U(28));
            graphics.DrawLine(pen, padding + columnWidth * 2, U(28), padding + columnWidth * 2, Height - U(28));
        }
    }

    private void DrawRow(Graphics graphics, int left, int top, int width,
        string caption, string value, Color color)
    {
        TextRenderer.DrawText(graphics, caption, CaptionFont,
            new Rectangle(left, top + U(14), width, U(16)), ReaderTheme.Muted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(graphics, value, ValueFont,
            new Rectangle(left, top + U(32), width, U(36)), color,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }

    private void DrawColumn(Graphics graphics, int left, int width,
        string caption, string value, Color color)
    {
        var captionBounds = new Rectangle(left, U(26), Math.Max(1, width - U(16)), U(18));
        TextRenderer.DrawText(graphics, caption, CaptionFont, captionBounds, ReaderTheme.Muted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        Font valueFont = ValueFont;
        if (TextRenderer.MeasureText(value, ValueFont).Width > width - U(14))
            valueFont = ValueSmallFont;
        var valueBounds = new Rectangle(left, U(50), Math.Max(1, width - U(16)), U(38));
        TextRenderer.DrawText(graphics, value, valueFont, valueBounds, color,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }
}

internal sealed class ReadingHeatmap : Control
{
    private static readonly Font TitleFont = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
    private static readonly Font SubtitleFont = new Font("Microsoft YaHei UI", 8.5f);
    private static readonly Font LabelFont = new Font("Microsoft YaHei UI", 7.5f);
    private static readonly Font EmptyFont = new Font("Microsoft YaHei UI", 9f);
    private static readonly string[] WeekdayLabels = { "一", "三", "五", "日" };
    private static readonly int[] WeekdayRows = { 0, 2, 4, 6 };
    private readonly ToolTip hint = new ToolTip();
    private readonly Dictionary<DateTime, int> daily = new Dictionary<DateTime, int>();
    private int year = DateTime.Now.Year;
    private long totalSeconds;
    private int readDays;
    private DateTime? hoverDate;
    private Rectangle gridArea;
    private int cell;
    private int gap;

    public ReadingHeatmap()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = ReaderTheme.Paper;
        AccessibleName = "年度阅读热点图";
    }

    public void SetData(int targetYear, Dictionary<DateTime, int> values, long total, int days)
    {
        year = targetYear;
        totalSeconds = total;
        readDays = days;
        daily.Clear();
        if (values != null)
        {
            foreach (var pair in values)
                daily[pair.Key.Date] = pair.Value;
        }
        Invalidate();
    }

    public int HeightForWidth(int width)
    {
        int columns = WeekColumns(year);
        metrics(width, columns, out cell, out gap);
        return U(76) + 7 * cell + 6 * gap + U(16) + U(14) + U(18);
    }

    private int U(int value)
    {
        return ReaderDpi.S(this, value);
    }

    private static int WeekColumns(int targetYear)
    {
        var first = new DateTime(targetYear, 1, 1);
        int offset = ((int)first.DayOfWeek + 6) % 7;
        int days = DateTime.IsLeapYear(targetYear) ? 366 : 365;
        return (offset + days + 6) / 7;
    }

    private static int MondayOffset(int targetYear)
    {
        return ((int)new DateTime(targetYear, 1, 1).DayOfWeek + 6) % 7;
    }

    private void metrics(int width, int columns, out int cellSize, out int gapSize)
    {
        int left = width >= U(420) ? U(30) : U(8);
        int available = Math.Max(U(40), width - left - U(22));
        gapSize = available >= U(480) ? U(3) : available >= U(300) ? U(2) : U(1);
        if ((available - (columns - 1) * gapSize) / columns < U(3)) gapSize = U(1);
        cellSize = (available - (columns - 1) * gapSize) / columns;
        cellSize = Math.Max(U(2), Math.Min(U(14), cellSize));
    }

    protected override void OnPaint(PaintEventArgs args)
    {
        var graphics = args.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var card = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
        using (var shape = ReaderTheme.Rounded(card, U(12)))
        using (var fill = new SolidBrush(ReaderTheme.Card))
        using (var pen = new Pen(ReaderTheme.Rule))
        {
            graphics.FillPath(fill, shape);
            graphics.DrawPath(pen, shape);
        }

        int columns = WeekColumns(year);
        metrics(Width, columns, out cell, out gap);
        int leftLabel = Width >= U(420) ? U(30) : U(8);

        TextRenderer.DrawText(graphics, "年度阅读足迹", TitleFont,
            new Rectangle(U(22), U(18), Math.Max(1, Width - U(44)), U(26)), ReaderTheme.Ink,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix);

        int days = readDays > 0 ? readDays : daily.Count(pair => pair.Value >= 60);
        string subtitle = string.Format(CultureInfo.InvariantCulture,
            "{0} 年 · 阅读 {1} 天", year, days);
        TextRenderer.DrawText(graphics, subtitle, SubtitleFont,
            new Rectangle(U(22), U(18), Math.Max(1, Width - U(44)), U(26)), ReaderTheme.Muted,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

        int monthTop = U(56);
        int offset = MondayOffset(year);
        int daysInYear = DateTime.IsLeapYear(year) ? 366 : 365;
        int lastLabelRight = int.MinValue;
        for (int month = 1; month <= 12; month++)
        {
            int dayIndex = new DateTime(year, month, 1).DayOfYear - 1;
            int column = (offset + dayIndex) / 7;
            int x = leftLabel + column * (cell + gap);
            string label = month.ToString(CultureInfo.InvariantCulture) + "月";
            int labelWidth = TextRenderer.MeasureText(label, LabelFont).Width;
            if (x < lastLabelRight + U(4)) continue;
            if (x + labelWidth > Width - U(10)) break;
            TextRenderer.DrawText(graphics, label, LabelFont,
                new Rectangle(x, monthTop, labelWidth + U(4), U(14)), ReaderTheme.Muted,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.NoPrefix);
            lastLabelRight = x + labelWidth;
        }

        int gridTop = monthTop + U(20);
        gridArea = new Rectangle(leftLabel, gridTop, columns * (cell + gap) - gap,
            7 * (cell + gap) - gap);
        if (cell >= U(7))
        {
            for (int index = 0; index < WeekdayRows.Length; index++)
            {
                TextRenderer.DrawText(graphics, WeekdayLabels[index], LabelFont,
                    new Rectangle(U(2), gridTop + WeekdayRows[index] * (cell + gap), leftLabel - U(4), cell + U(2)),
                    ReaderTheme.Muted, TextFormatFlags.Right | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            }
        }

        var emptyColor = ReaderTheme.EmptyCell;
        for (int dayIndex = 0; dayIndex < daysInYear; dayIndex++)
        {
            int position = offset + dayIndex;
            int column = position / 7;
            int row = position % 7;
            int x = leftLabel + column * (cell + gap);
            int y = gridTop + row * (cell + gap);
            var date = new DateTime(year, 1, 1).AddDays(dayIndex);
            int seconds;
            daily.TryGetValue(date, out seconds);
            int level = Level(seconds);
            using (var shape = ReaderTheme.Rounded(new Rectangle(x, y, cell, cell), Math.Max(1, cell / 4)))
            using (var brush = new SolidBrush(level == 0 ? emptyColor : LevelColor(level)))
                graphics.FillPath(brush, shape);
        }

        int legendY = gridArea.Bottom + U(16);
        DrawLegend(graphics, legendY);

        if (daily.Count == 0)
        {
            string empty = totalSeconds > 0 ? "暂未获取到每日明细" : "今年还没有阅读记录";
            TextRenderer.DrawText(graphics, empty, EmptyFont, gridArea, ReaderTheme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    private void DrawLegend(Graphics graphics, int y)
    {
        int square = U(10);
        int squareGap = U(3);
        string more = "多";
        string less = "少";
        int moreWidth = TextRenderer.MeasureText(more, LabelFont).Width;
        int lessWidth = TextRenderer.MeasureText(less, LabelFont).Width;
        int total = lessWidth + U(4) + 5 * square + 4 * squareGap + U(6) + moreWidth;
        int x = Math.Max(U(18), Width - U(18) - total);
        TextRenderer.DrawText(graphics, less, LabelFont, new Rectangle(x, y, lessWidth, U(14)),
            ReaderTheme.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        x += lessWidth + U(4);
        for (int level = 0; level <= 4; level++)
        {
            using (var shape = ReaderTheme.Rounded(new Rectangle(x, y + U(2), square, square), U(2)))
            using (var brush = new SolidBrush(level == 0 ? ReaderTheme.EmptyCell : LevelColor(level)))
                graphics.FillPath(brush, shape);
            x += square + squareGap;
        }
        TextRenderer.DrawText(graphics, more, LabelFont, new Rectangle(x + U(2), y, moreWidth, U(14)),
            ReaderTheme.Muted, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
    }

    private static int Level(int seconds)
    {
        if (seconds <= 0) return 0;
        if (seconds < 30 * 60) return 1;
        if (seconds < 60 * 60) return 2;
        if (seconds < 120 * 60) return 3;
        return 4;
    }

    private static Color LevelColor(int level)
    {
        switch (level)
        {
            case 1: return Blend(ReaderTheme.Card, ReaderTheme.Accent, 0.24);
            case 2: return Blend(ReaderTheme.Card, ReaderTheme.Accent, 0.44);
            case 3: return Blend(ReaderTheme.Card, ReaderTheme.Accent, 0.68);
            case 4: return ReaderTheme.Accent;
            default: return ReaderTheme.EmptyCell;
        }
    }

    private static Color Blend(Color from, Color to, double amount)
    {
        return Color.FromArgb(
            (int)Math.Round(from.R + (to.R - from.R) * amount),
            (int)Math.Round(from.G + (to.G - from.G) * amount),
            (int)Math.Round(from.B + (to.B - from.B) * amount));
    }

    protected override void OnMouseMove(MouseEventArgs args)
    {
        base.OnMouseMove(args);
        DateTime? date = DateAt(args.Location);
        if (date == hoverDate) return;
        hoverDate = date;
        if (!date.HasValue)
        {
            hint.Hide(this);
            return;
        }
        int seconds;
        daily.TryGetValue(date.Value, out seconds);
        string detail = date.Value.Date > DateTime.Today ? "未到"
            : seconds > 0 ? ReadingStatsFormat.Duration(seconds) : "未阅读";
        string text = string.Format(CultureInfo.InvariantCulture, "{0:yyyy-MM-dd} · {1}",
            date.Value, detail);
        hint.Show(text, this, args.X + 14, args.Y + 18, 4000);
    }

    protected override void OnMouseLeave(EventArgs args)
    {
        hoverDate = null;
        hint.Hide(this);
        base.OnMouseLeave(args);
    }

    private DateTime? DateAt(Point point)
    {
        if (cell <= 0 || gridArea.IsEmpty || !gridArea.Contains(point)) return null;
        int column = (point.X - gridArea.Left) / (cell + gap);
        int row = (point.Y - gridArea.Top) / (cell + gap);
        if (column < 0 || row < 0 || row > 6) return null;
        int x = gridArea.Left + column * (cell + gap);
        int y = gridArea.Top + row * (cell + gap);
        if (point.X >= x + cell || point.Y >= y + cell) return null;
        int dayIndex = column * 7 + row - MondayOffset(year);
        int daysInYear = DateTime.IsLeapYear(year) ? 366 : 365;
        if (dayIndex < 0 || dayIndex >= daysInYear) return null;
        return new DateTime(year, 1, 1).AddDays(dayIndex);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) hint.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed class RecentBooksView : Control
{
    private static readonly Font TitleFont = new Font("Microsoft YaHei UI", 10.5f, FontStyle.Bold);
    private static readonly Font SubtitleFont = new Font("Microsoft YaHei UI", 8.5f);
    private static readonly Font BookTitleFont = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
    private static readonly Font MetaFont = new Font("Microsoft YaHei UI", 8.5f);
    private static readonly Font DurationFont = new Font("Microsoft YaHei UI", 9.5f, FontStyle.Bold);
    private static readonly Dictionary<string, Image> Covers = new Dictionary<string, Image>();
    private static readonly HashSet<string> Downloading = new HashSet<string>();
    private readonly List<RecentBookStat> books = new List<RecentBookStat>();
    private int hovered = -1;

    public RecentBooksView()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
            ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        BackColor = ReaderTheme.Paper;
        AccessibleName = "最近阅读的五本书";
    }

    public void SetBooks(List<RecentBookStat> values)
    {
        books.Clear();
        if (values != null) books.AddRange(values);
        hovered = -1;
        foreach (var book in books)
            EnsureCover(book.CoverUrl);
        Invalidate();
    }

    public int HeightForWidth(int width)
    {
        return U(54) + Math.Max(1, books.Count) * U(72) + U(16);
    }

    private int U(int value)
    {
        return ReaderDpi.S(this, value);
    }

    private Rectangle RowAt(int index)
    {
        return new Rectangle(U(14), U(52) + index * U(72), Math.Max(1, Width - U(28)), U(66));
    }

    protected override void OnPaint(PaintEventArgs args)
    {
        var graphics = args.Graphics;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        var card = new Rectangle(0, 0, Math.Max(1, Width - 1), Math.Max(1, Height - 1));
        using (var shape = ReaderTheme.Rounded(card, U(12)))
        using (var fill = new SolidBrush(ReaderTheme.Card))
        using (var pen = new Pen(ReaderTheme.Rule))
        {
            graphics.FillPath(fill, shape);
            graphics.DrawPath(pen, shape);
        }

        TextRenderer.DrawText(graphics, "最近阅读", TitleFont,
            new Rectangle(U(22), U(18), Math.Max(1, Width - U(44)), U(26)), ReaderTheme.Ink,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(graphics, "累计阅读时长", SubtitleFont,
            new Rectangle(U(22), U(18), Math.Max(1, Width - U(44)), U(26)), ReaderTheme.Muted,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix);

        if (books.Count == 0)
        {
            TextRenderer.DrawText(graphics, "暂无最近阅读记录", MetaFont,
                new Rectangle(0, U(52), Width, U(66)), ReaderTheme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
            return;
        }

        for (int index = 0; index < books.Count; index++)
        {
            var row = RowAt(index);
            if (index == hovered)
            {
                using (var shape = ReaderTheme.Rounded(row, U(8)))
                using (var fill = new SolidBrush(ReaderTheme.AccentSoft))
                    graphics.FillPath(fill, shape);
            }
            DrawBook(graphics, books[index], row);
            if (index < books.Count - 1)
            {
                using (var pen = new Pen(ReaderTheme.Divider))
                    graphics.DrawLine(pen, row.Left + U(10), row.Bottom + U(2), row.Right - U(10), row.Bottom + U(2));
            }
        }
    }

    private void DrawBook(Graphics graphics, RecentBookStat book, Rectangle row)
    {
        var coverArea = new Rectangle(row.Left + U(8), row.Top + U(3), U(44), U(60));
        Image cover;
        lock (Covers) Covers.TryGetValue(book.CoverUrl ?? "", out cover);
        using (var shape = ReaderTheme.Rounded(coverArea, U(5)))
        {
            var state = graphics.Save();
            graphics.SetClip(shape);
            if (cover != null)
            {
                graphics.DrawImage(cover, coverArea);
            }
            else
            {
                using (var fill = new SolidBrush(ReaderTheme.AccentSoft))
                    graphics.FillRectangle(fill, coverArea);
                ReaderTheme.DrawGlyph(graphics, ReaderGlyph.Book,
                    new Rectangle(coverArea.Left + U(11), coverArea.Top + U(17), U(18), U(18)), ReaderTheme.AccentText);
            }
            graphics.Restore(state);
        }

        int durationWidth = Math.Max(U(96), Math.Min(U(150), Width / 4));
        int textLeft = coverArea.Right + U(16);
        int textRight = row.Right - U(16) - durationWidth - U(12);
        int textWidth = Math.Max(U(40), textRight - textLeft);

        TextRenderer.DrawText(graphics, book.Title, BookTitleFont,
            new Rectangle(textLeft, row.Top + U(12), textWidth, U(22)), ReaderTheme.Ink,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

        string meta = book.Author;
        if (book.Progress >= 0)
        {
            string progress = string.Format(CultureInfo.InvariantCulture, "已读 {0}%", book.Progress);
            meta = string.IsNullOrEmpty(meta) ? progress : meta + " · " + progress;
        }
        TextRenderer.DrawText(graphics, meta ?? "", MetaFont,
            new Rectangle(textLeft, row.Top + U(35), textWidth, U(18)), ReaderTheme.Muted,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);

        string duration = book.Seconds < 0 ? "—" : ReadingStatsFormat.Duration(book.Seconds);
        var durationArea = new Rectangle(row.Right - U(16) - durationWidth, row.Top + U(11), durationWidth, U(22));
        TextRenderer.DrawText(graphics, duration, DurationFont, durationArea, ReaderTheme.AccentText,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
        TextRenderer.DrawText(graphics, ReadingStatsFormat.RelativeDay(book.LastRead), MetaFont,
            new Rectangle(durationArea.Left, row.Top + U(35), durationWidth, U(18)), ReaderTheme.Muted,
            TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix);
    }

    protected override void OnMouseMove(MouseEventArgs args)
    {
        base.OnMouseMove(args);
        int next = -1;
        for (int index = 0; index < books.Count; index++)
        {
            if (RowAt(index).Contains(args.Location)) { next = index; break; }
        }
        if (next == hovered) return;
        hovered = next;
        Cursor = hovered >= 0 ? Cursors.Hand : Cursors.Default;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs args)
    {
        if (hovered != -1)
        {
            hovered = -1;
            Cursor = Cursors.Default;
            Invalidate();
        }
        base.OnMouseLeave(args);
    }

    private void EnsureCover(string address)
    {
        if (string.IsNullOrWhiteSpace(address)) return;
        lock (Covers)
        {
            if (Covers.ContainsKey(address) || Downloading.Contains(address)) return;
            Downloading.Add(address);
        }
        Task.Run(delegate
        {
            Image image = null;
            try
            {
                byte[] bytes = WeReadApi.DownloadImage(address);
                if (bytes != null && bytes.Length > 0)
                {
                    using (var stream = new MemoryStream(bytes))
                    using (var loaded = Image.FromStream(stream))
                        image = new Bitmap(loaded);
                }
            }
            catch (ArgumentException) { }
            catch (ExternalException) { }
            lock (Covers)
            {
                Downloading.Remove(address);
                if (image != null) Covers[address] = image;
            }
            if (image == null) return;
            try { BeginInvoke(new Action(Invalidate)); }
            catch (InvalidOperationException) { }
        });
    }
}

internal sealed class ReadingStatsHome : Panel
{
    private enum PageState { Connect, Loading, Error, Content }

    private readonly Label heading = new Label();
    private readonly Label subtitle = new Label();
    private readonly Label status = new Label();
    private readonly ReaderButton keyButton = new ReaderButton();
    private readonly ReaderButton refreshButton = new ReaderButton();
    private readonly FlowLayoutPanel scroller = new FlowLayoutPanel();
    private readonly StatsOverview overview = new StatsOverview();
    private readonly ReadingHeatmap heatmap = new ReadingHeatmap();
    private readonly RecentBooksView recent = new RecentBooksView();
    private readonly Label footer = new Label();
    private readonly Panel stateArea = new Panel();
    private readonly Panel illustration = new Panel();
    private readonly Label stateTitle = new Label();
    private readonly Label stateDetail = new Label();
    private readonly ReaderButton stateAction = new ReaderButton();
    private readonly LinkLabel stateLink = new LinkLabel();
    private readonly ToolTip hints = new ToolTip();
    private ReadingStatsSnapshot snapshot;
    private DateTime loadedAt = DateTime.MinValue;
    private string keyUsed;
    private string lastError;
    private bool loading;
    private bool reloadRequested;
    private bool layingOut;
    private PageState pageState = PageState.Connect;

    public Func<string> ApiKeyProvider;
    public event EventHandler ApiKeyRequested;

    public ReadingStatsHome()
    {
        DoubleBuffered = true;
        BackColor = ReaderTheme.Paper;

        heading.Text = "阅读统计";
        heading.Font = new Font("Microsoft YaHei UI", 18f, FontStyle.Bold);
        heading.ForeColor = ReaderTheme.Ink;
        heading.BackColor = ReaderTheme.Paper;
        heading.TextAlign = ContentAlignment.MiddleLeft;

        subtitle.Text = "微信读书 · 年度阅读足迹";
        subtitle.Font = ReaderTheme.Interface;
        subtitle.ForeColor = ReaderTheme.Muted;
        subtitle.BackColor = ReaderTheme.Paper;
        subtitle.TextAlign = ContentAlignment.MiddleLeft;

        status.Font = ReaderTheme.Interface;
        status.ForeColor = ReaderTheme.AccentText;
        status.BackColor = ReaderTheme.Paper;
        status.TextAlign = ContentAlignment.MiddleRight;
        status.Visible = false;

        keyButton.Text = "API Key";
        keyButton.Font = ReaderTheme.Interface;
        keyButton.ReaderStyle = ReaderButtonStyle.Outline;
        keyButton.BackColor = ReaderTheme.Paper;
        keyButton.Click += delegate { RaiseApiKeyRequested(); };
        hints.SetToolTip(keyButton, "设置微信读书 API Key");

        refreshButton.Glyph = ReaderGlyph.Refresh;
        refreshButton.GlyphOnly = true;
        refreshButton.Font = ReaderTheme.Interface;
        refreshButton.ReaderStyle = ReaderButtonStyle.Plain;
        refreshButton.BackColor = ReaderTheme.Paper;
        refreshButton.Click += delegate { RefreshNow(); };
        hints.SetToolTip(refreshButton, "刷新阅读统计");

        scroller.Dock = DockStyle.None;
        scroller.FlowDirection = FlowDirection.TopDown;
        scroller.WrapContents = false;
        scroller.AutoScroll = true;
        scroller.BackColor = ReaderTheme.Paper;
        scroller.Padding = new Padding(0, 2, 0, 20);
        overview.Margin = new Padding(0, 0, 0, 18);
        heatmap.Margin = new Padding(0, 0, 0, 18);
        recent.Margin = new Padding(0, 0, 0, 18);
        footer.Margin = new Padding(0);
        footer.Font = ReaderTheme.Interface;
        footer.ForeColor = ReaderTheme.Muted;
        footer.BackColor = ReaderTheme.Paper;
        footer.Text = "数据来自微信读书官方 Skill API，仅在本机展示。";
        footer.TextAlign = ContentAlignment.MiddleLeft;
        scroller.Controls.Add(overview);
        scroller.Controls.Add(heatmap);
        scroller.Controls.Add(recent);
        scroller.Controls.Add(footer);
        scroller.Resize += delegate { LayoutCards(); };

        BuildStateArea();

        Controls.Add(heading);
        Controls.Add(subtitle);
        Controls.Add(status);
        Controls.Add(keyButton);
        Controls.Add(refreshButton);
        Controls.Add(scroller);
        Controls.Add(stateArea);
        Layout += delegate { LayoutPage(); };
        scroller.Visible = false;
        stateArea.Visible = true;
        ShowState(PageState.Connect);
    }

    public void ActivatePage()
    {
        string key = CurrentKey();
        if (string.IsNullOrEmpty(key))
        {
            snapshot = null;
            keyUsed = null;
            ShowState(PageState.Connect);
            return;
        }
        if (snapshot != null && key == keyUsed)
        {
            ShowContent();
            if (DateTime.Now - loadedAt > TimeSpan.FromMinutes(10))
                BeginLoad(false);
            return;
        }
        BeginLoad(true);
    }

    public void ApplyTheme()
    {
        BackColor = ReaderTheme.Paper;
        heading.ForeColor = ReaderTheme.Ink;
        heading.BackColor = ReaderTheme.Paper;
        subtitle.ForeColor = ReaderTheme.Muted;
        subtitle.BackColor = ReaderTheme.Paper;
        status.BackColor = ReaderTheme.Paper;
        status.ForeColor = pageState == PageState.Content && !string.IsNullOrEmpty(lastError) ?
            ReaderTheme.DangerText : ReaderTheme.AccentText;
        keyButton.BackColor = ReaderTheme.Paper;
        refreshButton.BackColor = ReaderTheme.Paper;
        scroller.BackColor = ReaderTheme.Paper;
        overview.BackColor = ReaderTheme.Paper;
        heatmap.BackColor = ReaderTheme.Paper;
        recent.BackColor = ReaderTheme.Paper;
        footer.ForeColor = ReaderTheme.Muted;
        footer.BackColor = ReaderTheme.Paper;
        stateArea.BackColor = ReaderTheme.Paper;
        illustration.BackColor = ReaderTheme.Paper;
        stateTitle.ForeColor = ReaderTheme.Ink;
        stateTitle.BackColor = ReaderTheme.Paper;
        stateDetail.ForeColor = ReaderTheme.Muted;
        stateDetail.BackColor = ReaderTheme.Paper;
        stateAction.BackColor = ReaderTheme.Paper;
        stateLink.BackColor = ReaderTheme.Paper;
        stateLink.LinkColor = ReaderTheme.AccentText;
        stateLink.ActiveLinkColor = ReaderTheme.AccentInk;
        stateLink.VisitedLinkColor = ReaderTheme.AccentText;
        overview.Invalidate();
        heatmap.Invalidate();
        recent.Invalidate();
        illustration.Invalidate();
        Invalidate(true);
    }

    public void OnApiKeyChanged()
    {
        snapshot = null;
        keyUsed = null;
        loadedAt = DateTime.MinValue;
        lastError = null;
        if (string.IsNullOrEmpty(CurrentKey()))
        {
            ShowState(PageState.Connect);
            return;
        }
        if (loading)
        {
            reloadRequested = true;
            return;
        }
        BeginLoad(true);
    }

    public void RefreshNow()
    {
        BeginLoad(snapshot == null);
    }

    private void BuildStateArea()
    {
        stateArea.BackColor = ReaderTheme.Paper;
        illustration.Size = new Size(60, 60);
        illustration.BackColor = ReaderTheme.Paper;
        illustration.Paint += delegate(object sender, PaintEventArgs args)
        {
            args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int inset = ReaderDpi.S(illustration, 15);
            using (var shape = ReaderTheme.Rounded(new Rectangle(0, 0, illustration.Width - 1, illustration.Height - 1), ReaderDpi.S(illustration, 17)))
            using (var fill = new SolidBrush(ReaderTheme.AccentSoft))
                args.Graphics.FillPath(fill, shape);
            ReaderTheme.DrawGlyph(args.Graphics, ReaderGlyph.Book,
                new Rectangle(inset, inset, illustration.Width - inset * 2, illustration.Height - inset * 2), ReaderTheme.AccentText);
        };
        stateTitle.Font = ReaderTheme.Title;
        stateTitle.ForeColor = ReaderTheme.Ink;
        stateTitle.BackColor = ReaderTheme.Paper;
        stateTitle.TextAlign = ContentAlignment.MiddleCenter;
        stateDetail.Font = ReaderTheme.Interface;
        stateDetail.ForeColor = ReaderTheme.Muted;
        stateDetail.BackColor = ReaderTheme.Paper;
        stateDetail.TextAlign = ContentAlignment.TopCenter;
        stateAction.Font = ReaderTheme.Interface;
        stateAction.ReaderStyle = ReaderButtonStyle.Accent;
        stateAction.BackColor = ReaderTheme.Paper;
        stateAction.Click += delegate { StateActionClicked(); };
        stateLink.Font = ReaderTheme.Interface;
        stateLink.BackColor = ReaderTheme.Paper;
        stateLink.LinkColor = ReaderTheme.AccentText;
        stateLink.ActiveLinkColor = ReaderTheme.AccentInk;
        stateLink.VisitedLinkColor = ReaderTheme.AccentText;
        stateLink.LinkBehavior = LinkBehavior.HoverUnderline;
        stateLink.TextAlign = ContentAlignment.MiddleCenter;
        stateLink.LinkClicked += delegate { StateLinkClicked(); };
        stateArea.Controls.Add(illustration);
        stateArea.Controls.Add(stateTitle);
        stateArea.Controls.Add(stateDetail);
        stateArea.Controls.Add(stateAction);
        stateArea.Controls.Add(stateLink);
        stateArea.Layout += delegate { LayoutState(); };
    }

    private int U(int value)
    {
        return ReaderDpi.S(this, value);
    }

    private const int MaxContentWidth = 960;

    private int ContentLeft(int width)
    {
        return Math.Max(U(24), (width - ContentWidth(width)) / 2);
    }

    private int ContentWidth(int width)
    {
        return Math.Max(U(200), Math.Min(U(MaxContentWidth), width - U(48)));
    }

    private void LayoutPage()
    {
        int width = ClientSize.Width;
        int height = ClientSize.Height;
        int contentLeft = ContentLeft(width);
        int contentWidth = ContentWidth(width);
        bool narrow = width < U(560);
        int right = contentLeft + contentWidth;
        refreshButton.SetBounds(right - U(34), U(28), U(34), U(34));
        int keyWidth = U(narrow ? 54 : 88);
        keyButton.Text = narrow ? "Key" : "API Key";
        keyButton.SetBounds(refreshButton.Left - U(8) - keyWidth, U(28), keyWidth, U(34));
        int headerRight = narrow ? keyButton.Left - U(16) : keyButton.Left - U(110) - U(16);
        int headerWidth = Math.Max(U(120), headerRight - contentLeft);
        heading.SetBounds(contentLeft, U(20), headerWidth, U(36));
        subtitle.SetBounds(contentLeft, U(57), headerWidth, U(20));
        bool statusVisible = !narrow && pageState == PageState.Content;
        status.Visible = statusVisible;
        int statusLeft = Math.Max(contentLeft, keyButton.Left - U(110));
        status.SetBounds(statusLeft, U(35), U(102), U(20));
        scroller.SetBounds(0, U(92), width, Math.Max(0, height - U(92)));
        stateArea.SetBounds(0, U(92), width, Math.Max(0, height - U(92)));
        LayoutCards();
        LayoutState();
    }

    private void LayoutCards()
    {
        if (layingOut || scroller.ClientSize.Width <= 0) return;
        layingOut = true;
        try
        {
            int viewport = Math.Max(U(180), scroller.ClientSize.Width);
            int width = Math.Max(U(180), Math.Min(U(MaxContentWidth), viewport - U(48)));
            // 以页面宽度居中对齐，避免出现滚动条时整列向右偏。
            int offset = Math.Max(0, (Width - width) / 2);
            overview.Width = width;
            overview.Height = overview.HeightForWidth(width);
            overview.Margin = new Padding(offset, 0, 0, U(18));
            heatmap.Width = width;
            heatmap.Height = heatmap.HeightForWidth(width);
            heatmap.Margin = new Padding(offset, 0, 0, U(18));
            recent.Width = width;
            recent.Height = recent.HeightForWidth(width);
            recent.Margin = new Padding(offset, 0, 0, U(18));
            footer.Width = width;
            footer.Height = U(32);
            footer.Margin = new Padding(offset, 0, 0, 0);
        }
        finally { layingOut = false; }
    }

    private void LayoutState()
    {
        int width = stateArea.ClientSize.Width;
        int height = stateArea.ClientSize.Height;
        if (width <= 0 || height <= 0) return;
        int contentWidth = Math.Max(U(160), Math.Min(U(430), width - U(36)));
        bool compact = height < U(250);
        int blockHeight = U(compact ? 160 : 230);
        int y = Math.Max(U(10), (height - blockHeight) / 2);
        illustration.Visible = !compact;
        illustration.Location = new Point((width - illustration.Width) / 2, y);
        if (!compact) y += U(76);
        stateTitle.SetBounds((width - contentWidth) / 2, y, contentWidth, U(38));
        stateDetail.SetBounds((width - contentWidth) / 2, y + U(42), contentWidth, U(44));
        int actionWidth = Math.Min(contentWidth, U(170));
        stateAction.SetBounds((width - actionWidth) / 2, y + U(94), actionWidth, U(34));
        stateLink.SetBounds((width - contentWidth) / 2, y + U(136), contentWidth, U(22));
    }

    private void ShowContent()
    {
        pageState = PageState.Content;
        scroller.Visible = true;
        stateArea.Visible = false;
        status.Visible = Width >= 560;
        status.ForeColor = ReaderTheme.AccentText;
        status.Text = loading ? "正在同步…" : "● 已连接";
        LayoutPage();
    }

    private void ShowState(PageState state)
    {
        pageState = state;
        scroller.Visible = false;
        stateArea.Visible = true;
        stateArea.BringToFront();
        switch (state)
        {
            case PageState.Connect:
                stateTitle.Text = "连接微信读书";
                stateDetail.Text = "使用微信读书 Skill API Key，查看年度阅读足迹和最近阅读的五本书。";
                stateAction.Text = "填写 API Key";
                stateAction.Visible = true;
                stateLink.Text = "去微信读书获取 API Key";
                stateLink.Visible = true;
                status.Visible = false;
                break;
            case PageState.Loading:
                stateTitle.Text = "正在加载阅读统计";
                stateDetail.Text = string.IsNullOrEmpty(lastError) ? "首次加载需要几秒钟，请稍候。" : lastError;
                stateAction.Visible = false;
                stateLink.Visible = false;
                status.Visible = false;
                break;
            case PageState.Error:
                stateTitle.Text = "阅读统计加载失败";
                stateDetail.Text = string.IsNullOrEmpty(lastError) ? "请检查网络或 API Key 后重试。" : lastError;
                stateAction.Text = "重试";
                stateAction.Visible = true;
                stateLink.Text = "修改 API Key";
                stateLink.Visible = true;
                status.Visible = false;
                break;
        }
        LayoutState();
    }

    private void StateActionClicked()
    {
        if (pageState == PageState.Connect) RaiseApiKeyRequested();
        else RefreshNow();
    }

    private void StateLinkClicked()
    {
        if (pageState == PageState.Connect)
        {
            OpenApiKeyPage();
            return;
        }
        RaiseApiKeyRequested();
    }

    private void RaiseApiKeyRequested()
    {
        if (ApiKeyRequested != null) ApiKeyRequested(this, EventArgs.Empty);
    }

    private string CurrentKey()
    {
        if (ApiKeyProvider == null) return null;
        string key = ApiKeyProvider();
        return key == null ? null : key.Trim();
    }

    private void BeginLoad(bool showOverlay)
    {
        if (loading) return;
        string key = CurrentKey();
        if (string.IsNullOrEmpty(key))
        {
            snapshot = null;
            keyUsed = null;
            ShowState(PageState.Connect);
            return;
        }
        loading = true;
        reloadRequested = false;
        refreshButton.Enabled = false;
        keyButton.Enabled = false;
        if (showOverlay || snapshot == null) ShowState(PageState.Loading);
        else ShowContent();
        LoadAsync(key);
    }

    private async void LoadAsync(string key)
    {
        try
        {
            var service = new WeReadStatsService();
            int year = DateTime.Now.Year;
            var result = await Task.Run(() => service.Load(key, year));
            if (IsDisposed) return;
            if (CurrentKey() != key)
            {
                reloadRequested = true;
                return;
            }
            snapshot = result;
            keyUsed = key;
            loadedAt = DateTime.Now;
            lastError = null;
            overview.SetStats(result.TotalSeconds, result.AverageSeconds, result.ReadDays);
            heatmap.SetData(result.Year, result.DailySeconds, result.TotalSeconds, result.ReadDays);
            recent.SetBooks(result.RecentBooks);
            subtitle.Text = string.Format(CultureInfo.InvariantCulture,
                "{0} 年 · 数据来自微信读书", result.Year);
            ShowContent();
            LayoutCards();
        }
        catch (Exception error)
        {
            if (IsDisposed) return;
            if (CurrentKey() != key)
            {
                reloadRequested = true;
                return;
            }
            lastError = FriendlyError(error);
            if (snapshot != null)
            {
                ShowContent();
                status.Text = "● 刷新失败";
                status.ForeColor = ReaderTheme.DangerText;
                hints.SetToolTip(status, lastError);
            }
            else
            {
                ShowState(PageState.Error);
            }
        }
        finally
        {
            loading = false;
            if (!IsDisposed)
            {
                refreshButton.Enabled = true;
                keyButton.Enabled = true;
                if (pageState == PageState.Content)
                {
                    status.Text = string.IsNullOrEmpty(lastError) ? "● 已连接" : "● 刷新失败";
                    status.ForeColor = string.IsNullOrEmpty(lastError) ? ReaderTheme.AccentText : ReaderTheme.DangerText;
                }
            }
            if (reloadRequested && !IsDisposed)
            {
                reloadRequested = false;
                BeginLoad(true);
            }
        }
    }

    private static string FriendlyError(Exception error)
    {
        if (error is WeReadApiException) return error.Message;
        if (error is WebException) return "网络连接失败，请检查网络后重试。";
        if (error is TaskCanceledException) return "加载已取消，请重试。";
        return string.IsNullOrEmpty(error.Message) ? "阅读统计加载失败。" : error.Message;
    }

    private void OpenApiKeyPage()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "https://weread.qq.com/r/weread-skills") { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            MessageBox.Show(this, error.Message, "无法打开网页");
        }
    }

    protected override void OnPaint(PaintEventArgs args)
    {
        base.OnPaint(args);
        using (var pen = new Pen(ReaderTheme.Rule))
            args.Graphics.DrawLine(pen, 0, 91, Width, 91);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) hints.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed class ApiKeyDialog : Form
{
    private readonly TextBox input = new TextBox();
    private readonly Label note = new Label();

    public string ApiKey { get { return input.Text.Trim(); } }

    public ApiKeyDialog(string current)
    {
        SuspendLayout();
        Text = "微信读书 API Key";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(470, 264);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        BackColor = ReaderTheme.Paper;
        Font = ReaderTheme.Interface;

        var title = new Label
        {
            Text = "微信读书 API Key",
            Font = ReaderTheme.Display,
            ForeColor = ReaderTheme.Ink,
            BackColor = ReaderTheme.Paper,
            TextAlign = ContentAlignment.MiddleLeft,
            Bounds = new Rectangle(24, 18, 422, 32)
        };
        var description = new Label
        {
            Text = "在微信读书 App 的「我 → 设置 → 微信读书 Skill」中获取 Key，或打开 weread.qq.com/r/weread-skills。Key 只保存在本机的 settings.xml 中。",
            Font = ReaderTheme.Interface,
            ForeColor = ReaderTheme.Muted,
            BackColor = ReaderTheme.Paper,
            TextAlign = ContentAlignment.TopLeft,
            Bounds = new Rectangle(24, 54, 422, 46)
        };
        input.Font = new Font("Consolas", 10f);
        input.BorderStyle = BorderStyle.FixedSingle;
        input.BackColor = ReaderTheme.Input;
        input.ForeColor = ReaderTheme.Ink;
        input.Bounds = new Rectangle(24, 106, 422, 26);
        input.Text = current ?? "";
        note.Font = ReaderTheme.Interface;
        note.ForeColor = ReaderTheme.Muted;
        note.BackColor = ReaderTheme.Paper;
        note.Text = "API Key 通常以 wrk- 开头。";
        note.Bounds = new Rectangle(24, 138, 422, 20);

        var link = new LinkLabel
        {
            Text = "打开微信读书 Skill 页面",
            Font = ReaderTheme.Interface,
            BackColor = ReaderTheme.Paper,
            LinkColor = ReaderTheme.AccentText,
            ActiveLinkColor = ReaderTheme.AccentInk,
            VisitedLinkColor = ReaderTheme.AccentText,
            LinkBehavior = LinkBehavior.HoverUnderline,
            Bounds = new Rectangle(24, 160, 300, 22)
        };
        link.LinkClicked += delegate { OpenApiKeyPage(); };

        var save = new ReaderButton
        {
            Text = "保存",
            Font = ReaderTheme.Interface,
            ReaderStyle = ReaderButtonStyle.Accent,
            BackColor = ReaderTheme.Paper,
            Bounds = new Rectangle(342, 210, 104, 34)
        };
        save.Click += delegate
        {
            if (input.Text.Trim().Length == 0)
            {
                MessageBox.Show(this, "请填写 API Key，或点击「清除」。", "微信读书 API Key");
                return;
            }
            DialogResult = DialogResult.OK;
            Close();
        };
        var cancel = new ReaderButton
        {
            Text = "取消",
            Font = ReaderTheme.Interface,
            ReaderStyle = ReaderButtonStyle.Outline,
            BackColor = ReaderTheme.Paper,
            Bounds = new Rectangle(246, 210, 88, 34)
        };
        cancel.DialogResult = DialogResult.Cancel;
        var clear = new ReaderButton
        {
            Text = "清除",
            Font = ReaderTheme.Interface,
            ReaderStyle = ReaderButtonStyle.Outline,
            BackColor = ReaderTheme.Paper,
            Bounds = new Rectangle(24, 210, 72, 34)
        };
        clear.Click += delegate
        {
            input.Text = "";
            DialogResult = DialogResult.OK;
            Close();
        };

        AcceptButton = save;
        CancelButton = cancel;
        Controls.AddRange(new Control[] { title, description, input, note, link, save, cancel, clear });
        ResumeLayout(false);
    }

    private void OpenApiKeyPage()
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                "https://weread.qq.com/r/weread-skills") { UseShellExecute = true });
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            MessageBox.Show(this, error.Message, "无法打开网页");
        }
    }
}
