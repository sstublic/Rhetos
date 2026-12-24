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

using Microsoft.Data.SqlClient.Server;
using Microsoft.EntityFrameworkCore;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;

namespace Rhetos.Dom.DefaultConcepts
{
    /// <summary>
    /// EF Core on SQL Server: a query that filters by 200 or more IDs reads them from a table-valued parameter,
    /// so SQL Server can look up each ID by the key of the table type.
    /// SQL Server knows the size of the list because of the option that is added by <see cref="MsSqlIdListInterceptor"/>.
    /// </summary>
    public class MsSqlOrmUtility : EfCoreOrmUtility
    {
        /// <summary>
        /// The table type in the database, created by the DSL script IdList.rhe in this package.
        /// </summary>
        internal const string IdListTypeName = "Common.IdList";

        private readonly Lazy<DbContext> _dbContext;

        public MsSqlOrmUtility(Lazy<DbContext> dbContext)
        {
            _dbContext = dbContext;
        }

        /// <inheritdoc/>
        protected override IQueryable<TId> CreateIdListQuery<TId>(List<TId> ids) =>
            _dbContext.Value.Database.SqlQueryRaw<TId>(
                "SELECT Value FROM {0}", // EF Core reads a query of a scalar type from the column named 'Value'.
                new SqlParameter("RhetosIdList", SqlDbType.Structured) { TypeName = IdListTypeName, Value = CreateRecords(ids) });

        // The records are read on each execution of a command, and by each command of a split query, so each enumeration must return all IDs.
        // SqlClient sends each record before it reads the next one, so one instance is enough.
        private static IEnumerable<SqlDataRecord> CreateRecords<TId>(List<TId> ids)
        {
            var record = new SqlDataRecord(new SqlMetaData("Value", SqlDbType.UniqueIdentifier));
            foreach (TId id in ids)
            {
                record.SetValue(0, (object)id ?? DBNull.Value);
                yield return record;
            }
        }
    }
}
