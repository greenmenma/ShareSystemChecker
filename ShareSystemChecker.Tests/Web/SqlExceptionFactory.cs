using System.Reflection;
using Microsoft.Data.SqlClient;

namespace ShareSystemChecker.Tests.Web;

/// <summary>テスト用に SqlException をリフレクションで生成する（コンストラクターが internal のため）。</summary>
internal static class SqlExceptionFactory
{
    public static SqlException Create(int number, string message = "テスト用エラー")
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;

        // SqlError：int, byte, byte, string, string, string, int で始まるコンストラクターを使い、残りは既定値で埋める
        var errorCtor = typeof(SqlError).GetConstructors(flags)
            .Where(c =>
            {
                var p = c.GetParameters();
                return p.Length >= 7 && p[0].ParameterType == typeof(int) && p[1].ParameterType == typeof(byte)
                    && p[2].ParameterType == typeof(byte) && p[3].ParameterType == typeof(string)
                    && p[4].ParameterType == typeof(string) && p[5].ParameterType == typeof(string)
                    && p[6].ParameterType == typeof(int);
            })
            .OrderBy(c => c.GetParameters().Length)
            .First();
        var args = errorCtor.GetParameters().Select((p, i) => i switch
        {
            0 => number,
            1 => (byte)1,
            2 => (byte)14,
            3 => "server",
            4 => message,
            5 => "proc",
            6 => 1,
            _ => p.HasDefaultValue ? p.DefaultValue : (p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null),
        }).ToArray();
        var error = (SqlError)errorCtor.Invoke(args);

        var collection = (SqlErrorCollection)typeof(SqlErrorCollection).GetConstructors(flags).First().Invoke(null);
        typeof(SqlErrorCollection).GetMethod("Add", flags)!.Invoke(collection, [error]);

        var create = typeof(SqlException).GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .Where(m => m.Name == "CreateException")
            .Select(m => (Method: m, Params: m.GetParameters()))
            .Where(x => x.Params.Length >= 2 && x.Params[0].ParameterType == typeof(SqlErrorCollection)
                && x.Params[1].ParameterType == typeof(string))
            .OrderBy(x => x.Params.Length)
            .First();
        var createArgs = create.Params.Select((p, i) => i switch
        {
            0 => collection,
            1 => "16.0.0",
            _ => p.HasDefaultValue ? p.DefaultValue : (p.ParameterType.IsValueType ? Activator.CreateInstance(p.ParameterType) : null),
        }).ToArray();
        return (SqlException)create.Method.Invoke(null, createArgs)!;
    }
}
