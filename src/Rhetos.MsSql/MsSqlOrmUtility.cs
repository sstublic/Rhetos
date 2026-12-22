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

using System;
using System.Collections;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace Rhetos.Dom.DefaultConcepts
{
    /// <summary>
    /// EF Core on SQL Server: a list of 200 or more IDs in a query is inserted into the temporary table <see cref="MsSqlIdListTable"/>,
    /// and the query filters by a subquery on that table, so SQL Server can look up each ID by the table's key.
    /// A query plan may be reused for lists of other sizes.
    /// </summary>
    public class MsSqlOrmUtility : EfCoreOrmUtility
    {
        private readonly Lazy<MsSqlIdListTable> _idListTable;

        public MsSqlOrmUtility(Lazy<MsSqlIdListTable> idListTable)
        {
            _idListTable = idListTable;
        }

        /// <summary>
        /// Inserts the list into the temporary table, and returns the 'contains' operation on a subquery that reads the list from the table.
        /// A list that contains null is sent as one collection parameter (see the base method).
        /// </summary>
        protected override Expression SendLargeIdListToDatabase(MethodCallExpression contains, Expression list, ICollection ids, Expression id)
        {
            // The table holds no null. With a collection parameter, EF Core applies the configured null semantics to the list's null.
            // The ID type is the list's element type, so a list of Guid is never enumerated here.
            if (id.Type == typeof(Guid?) && ids.Cast<Guid?>().Contains(null))
                return base.SendLargeIdListToDatabase(contains, list, ids, id);

            Guid handle = _idListTable.Value.InsertIds(ids.Cast<Guid>());
            return Expression.Call(
                QueryableContainsGuidMethod,
                _idListTable.Value.QueryIds(handle).Expression,
                id.Type == typeof(Guid) ? id : Expression.Convert(id, typeof(Guid)));
        }

        private static readonly MethodInfo QueryableContainsGuidMethod = typeof(Queryable).GetMethods()
            .Single(method => method.Name == nameof(Queryable.Contains) && method.GetParameters().Length == 2)
            .MakeGenericMethod(typeof(Guid));
    }
}
