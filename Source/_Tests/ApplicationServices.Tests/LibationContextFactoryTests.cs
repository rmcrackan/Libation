using DataLayer;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Threading.Tasks;

namespace ApplicationServices.Tests;

[TestClass]
public class LibationContextFactoryTests
{
	[TestMethod]
	public void ApplyMigrations_includes_database_path_on_cantopen()
	{
		var missingPath = Path.Combine(Path.GetTempPath(), $"missing-dir-{Guid.NewGuid():N}", "LibationContext.db");
		using var context = LibationContextFactory.CreateSqlite($"Data Source={missingPath}");

		var ex = Assert.ThrowsExactly<InvalidOperationException>(() =>
			LibationContextFactory.ApplyMigrations(context, missingPath));

		StringAssert.Contains(ex.Message, missingPath);
		StringAssert.Contains(ex.Message, "cannot open");
		Assert.IsInstanceOfType<SqliteException>(ex.InnerException);
		Assert.AreEqual(14, ((SqliteException)ex.InnerException).SqliteErrorCode);
	}

	[TestMethod]
	public async Task ApplyMigrationsAsync_includes_database_path_on_cantopen()
	{
		var missingPath = Path.Combine(Path.GetTempPath(), $"missing-dir-{Guid.NewGuid():N}", "LibationContext.db");
		await using var context = LibationContextFactory.CreateSqlite($"Data Source={missingPath}");

		var ex = await Assert.ThrowsExactlyAsync<InvalidOperationException>(() =>
			LibationContextFactory.ApplyMigrationsAsync(context, missingPath));

		StringAssert.Contains(ex.Message, missingPath);
		StringAssert.Contains(ex.Message, "cannot open");
		Assert.IsInstanceOfType<SqliteException>(ex.InnerException);
		Assert.AreEqual(14, ((SqliteException)ex.InnerException).SqliteErrorCode);
	}
}
