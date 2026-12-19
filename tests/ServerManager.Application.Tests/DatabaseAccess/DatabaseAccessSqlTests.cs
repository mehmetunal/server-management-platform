using ServerManager.Application.DatabaseAccess;
using ServerManager.Domain.Enums;
using ServerManager.Infrastructure.DatabaseAccess;

namespace ServerManager.Application.Tests.DatabaseAccess;

public class DatabaseAccessSqlTests
{
    private const string Password = "Gen3rated!Pw-ForTests_0123456789";

    private static DatabaseAccessRequest Request(Action<DatabaseAccessRequestBuilder>? configure = null)
    {
        var builder = new DatabaseAccessRequestBuilder();
        configure?.Invoke(builder);
        return builder.Build();
    }

    [Fact]
    public void Generated_passwords_are_long_mixed_and_shell_safe()
    {
        var passwords = Enumerable.Range(0, 200).Select(_ => DatabasePasswordGenerator.Generate()).ToList();

        Assert.Equal(200, passwords.Distinct().Count());
        Assert.All(passwords, p =>
        {
            Assert.Equal(DatabasePasswordGenerator.DefaultLength, p.Length);
            Assert.Contains(p, char.IsUpper);
            Assert.Contains(p, char.IsLower);
            Assert.Contains(p, char.IsDigit);
            Assert.Contains(p, c => !char.IsLetterOrDigit(c));
            Assert.DoesNotContain(p, c => "'\"`\\$;=()\n\r ".Contains(c));
        });
    }

    [Fact]
    public void Scram_verifier_matches_reference_implementation() =>
        // Beklenen değer Python hashlib (pbkdf2_hmac + hmac) ile bağımsız olarak hesaplandı.
        Assert.Equal(
            "SCRAM-SHA-256$4096:AAECAwQFBgcICQoLDA0ODw==$aN8bwegB5vtHedmelqZjNc8r/Up5gl8szKoJx9FNXQQ=:nCrN7MIcNsKP9M7yt6Gv6hheQe+dOFCmTrXFIL8ldAk=",
            PostgresScram.CreateVerifier("Test-Password-123", Enumerable.Range(0, 16).Select(i => (byte)i).ToArray(), 4096));

    [Theory]
    [InlineData(DatabaseAccessLevel.ReadOnly, "[db_datareader]", "db_datawriter")]
    [InlineData(DatabaseAccessLevel.ReadWrite, "[db_datawriter]", "db_owner")]
    [InlineData(DatabaseAccessLevel.Owner, "[db_owner]", "db_datawriter")]
    public void SqlServer_create_grants_only_the_selected_database_role(DatabaseAccessLevel level, string expected, string absent)
    {
        var sql = DatabaseAccessSql.Build(Request(b => b.AccessLevel = level), Password).Sql;

        Assert.Contains("CREATE LOGIN [app_tavla] WITH PASSWORD = N'" + Password + "', CHECK_POLICY = ON", sql);
        Assert.Contains("EXEC [game_tavla].sys.sp_executesql", sql);
        Assert.Contains(expected, sql);
        Assert.DoesNotContain(absent, sql);
        Assert.DoesNotContain("sysadmin", sql);
        // Veritabanı adımı başarısız olursa login geri silinir.
        Assert.Contains("BEGIN CATCH\n  DROP LOGIN [app_tavla];\n  THROW;", sql);
    }

    [Fact]
    public void SqlServer_quoting_doubles_closing_brackets_and_quotes()
    {
        Assert.Equal("[a]]b]", DatabaseAccessSql.SqlServerId("a]b"));
        Assert.Equal("N'a''b'", DatabaseAccessSql.SqlServerString("a'b"));
    }

    [Fact]
    public void Postgres_create_sends_scram_verifier_in_one_transaction_never_plaintext()
    {
        var verifier = PostgresScram.CreateVerifier(Password);
        var script = DatabaseAccessSql.Build(Request(b => b.Engine = BackupDatabaseEngine.PostgreSql), Password, verifier);

        Assert.DoesNotContain(Password, script.Sql);
        Assert.Contains($"CREATE ROLE \"app_tavla\" LOGIN PASSWORD '{verifier}' NOSUPERUSER NOCREATEDB NOCREATEROLE", script.Sql);
        Assert.True(script.SingleTransaction);
        Assert.Equal("game_tavla", script.Database);
    }

    [Fact]
    public void Postgres_reset_without_explicit_verifier_still_hashes()
    {
        var sql = DatabaseAccessSql.Build(Request(b =>
        {
            b.Engine = BackupDatabaseEngine.PostgreSql;
            b.Shortcut = DatabaseShortcut.ResetPassword;
        }), Password).Sql;

        Assert.DoesNotContain(Password, sql);
        Assert.Contains("PASSWORD 'SCRAM-SHA-256$4096:", sql);
    }

    [Fact]
    public void MySql_create_checks_database_and_grants_on_single_schema()
    {
        var script = DatabaseAccessSql.Build(Request(b =>
        {
            b.Engine = BackupDatabaseEngine.MySql;
            b.AccessLevel = DatabaseAccessLevel.ReadOnly;
        }), Password);

        Assert.Equal("game_tavla", script.RequiredDatabase);
        Assert.Contains("CREATE USER 'app_tavla'@'%' IDENTIFIED BY", script.Sql);
        Assert.Contains("GRANT SELECT ON `game_tavla`.* TO 'app_tavla'@'%'", script.Sql);
        Assert.DoesNotContain("GRANT OPTION", script.Sql);
        Assert.DoesNotContain("*.*", script.Sql);
    }

    [Fact]
    public void MySql_string_escapes_backslash_and_quote() =>
        Assert.Equal(@"'a\\b''c'", DatabaseAccessSql.MySqlString(@"a\b'c"));

    [Fact]
    public void Build_refuses_invalid_requests() =>
        Assert.Throws<ArgumentException>(() => DatabaseAccessSql.Build(Request(b => b.TargetUser = "x]; DROP LOGIN sa"), Password));

    [Fact]
    public void Parses_login_rows_and_ignores_noise()
    {
        var logins = DatabaseAccessSql.ParseLogins("Changed database context\n@@row|sa|1|1\n@@row|app_tavla|0|0\r\n@@row|broken\n");

        Assert.Equal([new DatabaseLogin("sa", true, true), new DatabaseLogin("app_tavla", false, false)], logins);
    }

    [Theory]
    [InlineData(BackupDatabaseEngine.SqlServer, "SQLCMDPASSWORD", "-x")]
    [InlineData(BackupDatabaseEngine.PostgreSql, "PGPASSWORD", "ON_ERROR_STOP=1")]
    [InlineData(BackupDatabaseEngine.MySql, "MYSQL_PWD", "--protocol=TCP")]
    public void Command_line_never_contains_passwords_or_sql(BackupDatabaseEngine engine, string passwordVariable, string flag)
    {
        var request = Request(b => b.Engine = engine);
        var script = DatabaseAccessSql.Build(request, Password);

        var command = DatabaseAccessCommands.Command(request, script);
        var input = DatabaseAccessCommands.StandardInput(request, script);

        Assert.DoesNotContain(Password, command);
        Assert.DoesNotContain(request.AdminPassword, command);
        Assert.DoesNotContain("CREATE", command);
        Assert.Contains(passwordVariable, command);
        Assert.Contains(flag, command);
        Assert.StartsWith("docker exec -i 'mssql-iokfme' sh -c ", command);
        Assert.StartsWith(request.AdminPassword + "\n", input);
        Assert.EndsWith(script.Sql, input);
    }

    [Fact]
    public void Runs_on_host_when_no_container_is_given()
    {
        var request = Request(b => b.ContainerName = null);
        Assert.StartsWith("sh -c ", DatabaseAccessCommands.Command(request, DatabaseAccessSql.Build(request, Password)));
    }
}
