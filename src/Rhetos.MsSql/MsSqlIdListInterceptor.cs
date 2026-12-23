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
using System.Data.Common;
using System.Linq;

namespace Rhetos.Dom.DefaultConcepts
{
    /// <summary>
    /// Adds <c>OPTION (RECOMPILE)</c> to each EF Core command that reads a list of IDs from a table-valued parameter, see <see cref="MsSqlOrmUtility"/>.
    /// Without the option, SQL Server would reuse the query plan that was made for the size of an earlier list.
    /// </summary>
    public class MsSqlIdListInterceptor : DbCommandInterceptor
    {
        /// <inheritdoc/>
        public override DbCommand CommandInitialized(CommandEndEventData eventData, DbCommand result)
        {
            if (result.Parameters.Cast<SqlParameter>().Any(parameter => parameter.TypeName == MsSqlOrmUtility.IdListTypeName))
                result.CommandText += "\nOPTION (RECOMPILE)";

            return result;
        }
    }
}
