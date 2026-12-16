using EnvManager.Core.Services;

namespace EnvManager.Core.Tests;

public class ServiceFilterTests
{
    [Theory]
    [InlineData("MySQL80", "MySQL80", true)]
    [InlineData("mysql_local", "MySQL Local", true)]
    [InlineData("DBService", "MySQL Server 8.0", true)]
    [InlineData("MariaDB", "MariaDB", false)]
    [InlineData("MySQLBackupHelper", "Backup", true)]
    [InlineData("PostgreSQL", "postgres", false)]
    public void IsMySql_MatchesPrefixOnly(string name, string display, bool expect)
        => Assert.Equal(expect, MySqlServiceFilter.IsMySql(name, display));
}
