using Microsoft.EntityFrameworkCore;

namespace panialera.Data;

// The database lives in a folder synced to Google Drive, and the phone downloads only
// panialera.db. SQLite first writes changes to panialera.db-wal and moves them to the main file
// later (when that file grows or the app closes), so something just saved may not reach the
// phone for hours. FlushAsync moves it now, with a passive checkpoint: it neither waits for nor
// blocks other connections. It never throws: a failure only goes to the log.
public static class DatabaseFile
{
    public static async Task FlushAsync(IDbContextFactory<PanialContext> factory, string reason)
    {
        try
        {
            await using var db = factory.CreateDbContext();
            var connection = db.Database.GetDbConnection();
            await connection.OpenAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA wal_checkpoint(PASSIVE);";
            await using var reader = await command.ExecuteReaderAsync();
            if (await reader.ReadAsync())
                Logger.Info($"Database moved to its main file ({reason}): busy {reader.GetInt32(0)}, " +
                            $"WAL pages {reader.GetInt32(1)}, copied {reader.GetInt32(2)}");
        }
        catch (Exception ex)
        {
            Logger.Error($"Could not move the database to its main file ({reason})", ex);
        }
    }
}
