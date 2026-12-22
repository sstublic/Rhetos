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
    /// The temporary table #RhetosIdList on the current database connection, that holds the lists of IDs used in queries.
    /// Each list is identified by its handle. The rows are not deleted; SQL Server removes the table
    /// when the connection is closed or reused from the connection pool.
    /// </summary>
    public class MsSqlIdListTable
    {
        private const string TableName = "#RhetosIdList";

        // The command has no parameters, so it is not executed in sp_executesql, and the temporary table outlives the command.
        // A list may contain null, so the key is a unique index instead of a primary key.
        // Do not add a named constraint: it would block other sessions from creating their table until the transaction ends.
        private const string CreateTableSql = $"CREATE TABLE {TableName} (Handle uniqueidentifier NOT NULL, Value uniqueidentifier NULL, INDEX IX_RhetosIdList UNIQUE CLUSTERED (Handle, Value));";

        private const string InsertIdsSql = $"INSERT INTO {TableName} (Handle, Value) SELECT {{0}}, value FROM OPENJSON({{1}}) WITH (value uniqueidentifier '$');";

        // EF Core reads a query of a scalar type from the column named 'Value'.
        private const string QueryIdsSql = $"SELECT Value FROM {TableName} WHERE Handle = {{0}}";

        private readonly ISqlExecuter _sqlExecuter;
        private readonly DbContext _dbContext;

        /// <summary>
        /// Creates the temporary table on the connection of <paramref name="sqlExecuter"/>, which is the connection of <paramref name="dbContext"/>.
        /// </summary>
        public MsSqlIdListTable(ISqlExecuter sqlExecuter, DbContext dbContext)
        {
            _sqlExecuter = sqlExecuter;
            _dbContext = dbContext;
            _sqlExecuter.ExecuteSql(CreateTableSql);
        }

        /// <summary>
        /// Inserts the distinct IDs, and null if the list contains it, into the table as a new list, and returns the list's handle for <see cref="QueryIds"/>.
        /// </summary>
        public Guid InsertIds(IEnumerable<Guid?> ids)
        {
            var handle = Guid.NewGuid();
            _sqlExecuter.ExecuteSqlRaw(
                InsertIdsSql,
                [
                    new SqlParameter("@handle", SqlDbType.UniqueIdentifier) { Value = handle },
                    new SqlParameter("@ids", SqlDbType.NVarChar, -1) { Value = JsonSerializer.Serialize(ids.Distinct()) },
                ]);
            return handle;
        }

        /// <summary>
        /// Returns the EF Core query that reads the IDs of the list with the given handle, for composing into other queries of the same <see cref="DbContext"/>.
        /// The handle is a query parameter.
        /// </summary>
        public IQueryable<Guid?> QueryIds(Guid handle) => _dbContext.Database.SqlQueryRaw<Guid?>(QueryIdsSql, handle);
    }
}
