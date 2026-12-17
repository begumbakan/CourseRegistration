using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;

namespace CourseRegistration.Functions.Infrastructure;

/// <summary>
/// Opens connections to the Azure SQL database.
/// The connection string comes from the "SqlConnectionString" app setting
/// (local.settings.json locally, Function App configuration in Azure).
/// </summary>
public static class Db
{
    public static async Task<SqlConnection> OpenAsync()
    {
        var connectionString = Environment.GetEnvironmentVariable("SqlConnectionString");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new PermanentFailureException("SqlConnectionString is not configured.");
        }

        var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        return connection;
    }
}
