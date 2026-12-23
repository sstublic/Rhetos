/*
    Copyright (C) 2014 Omega software d.o.o.

    This file is part of Rhetos.

    This program is free software: you can redistribute it and/or modify
    it under the terms of the GNU Affero General Public License as
    published by the Free Software Foundation, either version 3 of the
    License, or (at your option) any later version.

    This program is distributed in the hope that it will be useful,
    but WITHOUT ANY WARRANTY; without even the implied warranty of
    MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
    GNU Affero General Public License for more details.

    You should have received a copy of the GNU Affero General Public License
    along with this program.  If not, see <http://www.gnu.org/licenses/>.
*/

using Microsoft.EntityFrameworkCore;
using Rhetos.Utilities;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text.Json;

namespace Rhetos.Dom.DefaultConcepts
{
    /// <summary>
    /// Temporary tables on the current database connection, one for each list of IDs used in queries.
    /// The tables are not dropped; SQL Server removes them when the transaction is rolled back,
    /// or the connection is closed or reused from the connection pool.
    /// </summary>
    public class MsSqlIdListTable
    {
        public const string TableNamePrefix = "#RhetosIdList";

        // The command has no parameters, so it is not executed in sp_executesql, and the temporary table outlives the command.
        // A list may contain null, so the key is a unique index instead of a primary key.
        // Do not add a named constraint: it would block other sessions from creating their table until the transaction ends.
        private const string TableDefinition = "(Value uniqueidentifier NULL, INDEX IX_RhetosIdList UNIQUE CLUSTERED (Value));";

        private readonly ISqlExecuter _sqlExecuter;
        private readonly DbContext _dbContext;
        private int _tableCount;

        public MsSqlIdListTable(ISqlExecuter sqlExecuter, DbContext dbContext)
        {
            _sqlExecuter = sqlExecuter;
            _dbContext = dbContext;
        }

        /// <summary>
        /// Inserts the distinct IDs, and null if the list contains it, into a new table,
        /// and returns the EF Core query that reads them, for composing into other queries of the same <see cref="DbContext"/>.
        /// </summary>
        public IQueryable<Guid?> InsertIds(IEnumerable<Guid?> ids)
        {
            // The names repeat on other connections, so EF Core and Query Store see the same queries again.
            string table = $"{TableNamePrefix}{++_tableCount}";
            _sqlExecuter.ExecuteSql($"CREATE TABLE {table} {TableDefinition}");
            _sqlExecuter.ExecuteSqlRaw(
                $"INSERT INTO {table} (Value) SELECT value FROM OPENJSON({{0}}) WITH (value uniqueidentifier '$');",
                [new SqlParameter("@ids", SqlDbType.NVarChar, -1) { Value = JsonSerializer.Serialize(ids.Distinct()) }]);
            string queryIdsSql = $"SELECT Value FROM {table}"; // EF Core reads a query of a scalar type from the column named 'Value'.
            return _dbContext.Database.SqlQueryRaw<Guid?>(queryIdsSql);
        }
    }
}
