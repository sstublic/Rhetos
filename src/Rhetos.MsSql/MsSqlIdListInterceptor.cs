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

using Microsoft.EntityFrameworkCore.Diagnostics;
using System;
using System.Data.Common;
using System.Threading;
using System.Threading.Tasks;

namespace Rhetos.Dom.DefaultConcepts
{
    /// <summary>
    /// SQL Server creates a new query plan for each query that reads a list of IDs from <see cref="MsSqlIdListTable"/>.
    /// Without it, SQL Server would reuse the plan of an earlier query with the same text on the same connection,
    /// that was made for the size of an earlier list.
    /// </summary>
    public class MsSqlIdListInterceptor : DbCommandInterceptor
    {
        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            AddRecompileOption(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            AddRecompileOption(command);
            return new(result);
        }

        // ExecuteUpdate and ExecuteDelete.
        public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
        {
            AddRecompileOption(command);
            return result;
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            AddRecompileOption(command);
            return new(result);
        }

        private static void AddRecompileOption(DbCommand command)
        {
            if (command.CommandText.Contains(MsSqlIdListTable.TableNamePrefix, StringComparison.Ordinal))
                command.CommandText += "\nOPTION (RECOMPILE)";
        }
    }
}
