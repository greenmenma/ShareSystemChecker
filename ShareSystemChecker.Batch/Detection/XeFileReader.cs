using System.Data;
using Microsoft.Data.SqlClient;
using ShareSystemChecker.Batch.Sql;

namespace ShareSystemChecker.Batch.Detection;

/// <summary>拡張イベントファイルの読み取り結果。LastFile/LastOffset は最後に読んだ行の位置（行がなければ入力のまま）。</summary>
public sealed record XeReadResult(IReadOnlyList<string> EventXmls, string? LastFile, long? LastOffset);

/// <summary>拡張イベントの event_file を sys.fn_xe_file_target_read_file で前回の続きから読む。</summary>
public sealed class XeFileReader(string monitoredConnectionString)
{
    private readonly string _connectionString = BatchConnection.WithApplicationName(monitoredConnectionString);

    // 25717：OS エラーでファイルを読めない（ファイルなし等）
    // 25722：オフセットがファイル内に存在しない（lastFile がパターンに一致しない場合も、実測ではこの番号）
    private const int FileReadError = 25717;
    private const int InvalidOffsetError = 25722;

    /// <summary>
    /// xeFilePath の拡張子の前に * を付けたパターンで、lastFile/lastOffset の続きから読む。
    /// 保存済みのファイルがロールオーバーで消えていた場合は先頭から読み直す（重複はインシデントのまとめ処理で吸収する）。
    /// </summary>
    public async Task<XeReadResult> ReadAsync(string xeFilePath, string? lastFile, long? lastOffset, CancellationToken ct)
    {
        var pattern = ToPattern(xeFilePath);
        await using var conn = await BatchConnection.OpenAsync(_connectionString, ct);

        // 未保存、または保存済みファイルが今のパターンに属さない（Web が別フォルダ・別名で再有効化した）なら先頭から
        if (lastFile is null || lastOffset is null || !BelongsToPattern(lastFile, pattern))
            return await ReadCoreAsync(conn, pattern, null, null, ct);

        XeReadResult result;
        try
        {
            result = await ReadCoreAsync(conn, pattern, lastFile, lastOffset, ct);
        }
        catch (SqlException ex) when (ex.Number is FileReadError or InvalidOffsetError)
        {
            // 保存済みファイルが無い（ロールオーバーで削除）・オフセットが不正 → 先頭から読み直す
            return await ReadCoreAsync(conn, pattern, null, null, ct);
        }

        // 何も返らなかったときは、保存済みファイルがまだあるかを確かめる（無ければ先頭から）
        if (result.EventXmls.Count == 0 && !await FileHasEventsAsync(conn, lastFile, ct))
            return await ReadCoreAsync(conn, pattern, null, null, ct);
        return result;
    }

    /// <summary>"/a/b/name.xel" → "/a/b/name*.xel"（拡張子がなければ末尾に *）。</summary>
    public static string ToPattern(string xeFilePath)
    {
        var sepIndex = Math.Max(xeFilePath.LastIndexOf('/'), xeFilePath.LastIndexOf('\\'));
        var dot = xeFilePath.LastIndexOf('.');
        return dot > sepIndex ? xeFilePath[..dot] + "*" + xeFilePath[dot..] : xeFilePath + "*";
    }

    /// <summary>file が pattern の「ディレクトリ＋ベース名（* の手前まで）」で始まるか（大文字小文字・区切り文字 / と \ の違いは区別しない）。</summary>
    public static bool BelongsToPattern(string file, string pattern)
    {
        var star = pattern.IndexOf('*');
        var prefix = star >= 0 ? pattern[..star] : pattern;
        return NormalizeSeparators(file).StartsWith(NormalizeSeparators(prefix), StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizeSeparators(string path) => path.Replace('\\', '/');

    private static async Task<XeReadResult> ReadCoreAsync(SqlConnection conn, string pattern, string? lastFile,
        long? lastOffset, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT CAST(event_data AS nvarchar(max)) AS event_data, file_name, file_offset
            FROM sys.fn_xe_file_target_read_file(@pattern, NULL, @lastFile, @lastOffset);
            """;
        cmd.CommandTimeout = 120;
        cmd.Parameters.Add("@pattern", SqlDbType.NVarChar, 400).Value = pattern;
        cmd.Parameters.Add("@lastFile", SqlDbType.NVarChar, 400).Value = BatchConnection.Db(lastFile);
        cmd.Parameters.Add("@lastOffset", SqlDbType.BigInt).Value = BatchConnection.Db(lastOffset);

        var events = new List<string>();
        string? file = lastFile;
        long? offset = lastOffset;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var rowFile = reader.GetString(1);
            var rowOffset = reader.GetInt64(2);
            // SQL Server は保存位置（initial_offset）のブロックを含めず次から返す（実測で確認）。念のため同じ位置は除く
            if (lastFile != null && rowOffset == lastOffset && string.Equals(rowFile, lastFile, StringComparison.OrdinalIgnoreCase))
                continue;
            events.Add(reader.GetString(0));
            file = rowFile;
            offset = rowOffset;
        }
        return new XeReadResult(events, file, offset);
    }

    /// <summary>保存済みファイルが今も読めて、イベントを含むか。</summary>
    private static async Task<bool> FileHasEventsAsync(SqlConnection conn, string file, CancellationToken ct)
    {
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT TOP (1) 1 FROM sys.fn_xe_file_target_read_file(@file, NULL, NULL, NULL);";
            cmd.CommandTimeout = 60;
            cmd.Parameters.Add("@file", SqlDbType.NVarChar, 400).Value = file;
            return await cmd.ExecuteScalarAsync(ct) is not null;
        }
        catch (SqlException ex) when (ex.Number is FileReadError or InvalidOffsetError)
        {
            return false;
        }
    }
}
