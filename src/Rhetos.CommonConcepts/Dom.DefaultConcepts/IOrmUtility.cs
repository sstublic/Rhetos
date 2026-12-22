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
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;

namespace Rhetos.Dom.DefaultConcepts
{
    public interface IOrmUtility
    {
        MethodInfo CastToStringMethod { get; }
        MethodInfo ContainsCaseInsensitiveMethod { get; }
        MethodInfo EndsWithCaseInsensitiveMethod { get; }
        MethodInfo EqualsCaseInsensitiveMethod { get; }
        MethodInfo GuidIsGreaterThanMethod { get; }
        MethodInfo GuidIsGreaterThanOrEqualMethod { get; }
        MethodInfo GuidIsLessThanMethod { get; }
        MethodInfo GuidIsLessThanOrEqualMethod { get; }
        MethodInfo IsGreaterThanMethod { get; }
        MethodInfo IsGreaterThanOrEqualMethod { get; }
        MethodInfo IsLessThanMethod { get; }
        MethodInfo IsLessThanOrEqualMethod { get; }
        MethodInfo NotEqualsCaseInsensitiveMethod { get; }
        MethodInfo StartsWithCaseInsensitiveMethod { get; }

        /// <summary>
        /// Untyped version of <see cref="OptimizeContains{T}(Expression{Func{T, bool}})"/> method,
        /// for when it is not convenient the use the generic method.
        /// </summary>
        Expression OptimizeContains(Expression expressionToOptimize);

        /// <summary>
        /// Optimizes the 'contains' operations in the predicate for the given query, for example depending on the query provider.
        /// The returned predicate should only be applied to this query.
        /// On EF Core with SQL Server, this method inserts each list of 200 or more IDs that does not contain null
        /// into a temporary table of the current database connection, and the returned predicate reads the list from that table:
        /// the list's values are copied when this method is called, so later changes of the list are not seen by the query.
        /// </summary>
        /// <remarks>
        /// Apply this method when applying the predicate to the query, in addition to <see cref="OptimizeContains(Expression)"/>
        /// that is applied when creating the predicate. The default implementation returns the predicate unchanged.
        /// </remarks>
        Expression OptimizeContains(IQueryable query, Expression predicate) => predicate;

        /// <summary>
        /// Optimizes LINQ expression <c>item => ids.Contains(memberSelector)</c>.
        /// The same optimization is applied by <see cref="WhereContains{T}(IQueryable{T}, List{Guid}, Expression{Func{T, Guid}})"/> method, with a different syntax.
        /// </summary>
        /// <remarks>
        /// Entity Framework 6.1.3 has performance issues with Contains method: it does not cache the compiled SQL
        /// if the LINQ query has Contains method, and the compilation can take significant amount on time on complex queries.
        /// </remarks>
        Expression<Func<T, bool>> OptimizeContains<T>(Expression<Func<T, bool>> expressionToOptimize);

        /// <summary>
        /// Optimized alternative to LINQ operation: <c>query.Where(item => ids.Contains(memberSelector))</c>.
        /// The same optimization is applied by <see cref="OptimizeContains(Expression)"/> method, with a different syntax.
        /// On EF Core with SQL Server, this method inserts a list of 200 or more IDs into a temporary table
        /// of the current database connection, and the returned query reads the list from that table:
        /// the list's values are copied when this method is called, so later changes of the list are not seen by the query.
        /// </summary>
        /// <remarks>
        /// Entity Framework 6.1.3 has performance issues with Contains method: it does not cache the compiled SQL
        /// if the LINQ query has Contains method, and the compilation can take significant amount on time on complex queries.
        /// </remarks>
        IQueryable<T> WhereContains<T>(IQueryable<T> query, List<Guid> ids, Expression<Func<T, Guid>> memberSelector);

        /// <summary>
        /// On EF Core, the `items.Contains(member)` method does not work well in generated lambda expression, if the `items` is provided as a ConstantExpression.
        /// It works well on EF6, but on EF Core the 'items' list or query needs to be provided as a field or a property of some other "wrapper" class.
        /// When writing a lambda expression directly in C# source, the compiler automatically generates the wrapper class (it is the "closure" for the lambda expression),
        /// but when generating the lambda expression dynamically, we need to generate a wrapper class.
        /// This might be improved in newer versions of EF Core, then this method might be simplified to simply return the ConstantExpression.
        /// </summary>
        /// <returns></returns>
        public Expression CreateContainsItemsExpression<TItems>(TItems items);
    }
}