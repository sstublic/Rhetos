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
using Microsoft.EntityFrameworkCore.Query;
using System.Collections;
using System.Linq.Expressions;
using System.Reflection;

namespace Rhetos.Dom.DefaultConcepts
{
    /// <summary>
    /// Helper methods for the 'contains' operation in LINQ queries, with the same API as in the EF6 provider.
    /// </summary>
    public static class EFExpression
    {
        /// <summary>
        /// Optimized alternative to LINQ operation: <c>query.Where(item => ids.Contains(memberSelector))</c>.
        /// On an EF Core query, a list of 200 or more IDs is sent to the database as one collection parameter
        /// (SQL Server: a JSON parameter with OPENJSON, PostgreSQL: an array parameter).
        /// A smaller list keeps EF Core's default translation of the 'contains' operation.
        /// </summary>
        /// <remarks>
        /// The OPENJSON translation on SQL Server requires the database compatibility level 130 or higher.
        /// </remarks>
        [Obsolete("Use the method ExecutionContext.OrmUtility.WhereContains instead. On SQL Server, this method sends 200 or more IDs as a JSON parameter, which can make the query slow.")]
        public static IQueryable<T> WhereContains<T>(this IQueryable<T> query, List<Guid> ids, Expression<Func<T, Guid>> memberSelector) =>
            WhereContains(query, ids, memberSelector, new EfCoreOrmUtility());

        internal static IQueryable<T> WhereContains<T>(IQueryable<T> query, List<Guid> ids, Expression<Func<T, Guid>> memberSelector, EfCoreOrmUtility ormUtility)
        {
            Expression<Func<List<Guid>>> idsLambda = () => ids;
            var idsContainsExpression = (Expression<Func<T, bool>>)Expression.Lambda(
                Expression.Call(
                    idsLambda.Body,
                    ListOfGuidContainsMethod,
                    memberSelector.Body),
                memberSelector.Parameters.Single());
            return query.Where((Expression<Func<T, bool>>)OptimizeContains(query, idsContainsExpression, ormUtility));
        }

        static readonly MethodInfo ListOfGuidContainsMethod = typeof(List<Guid>).GetMethod("Contains");

        /// <summary>
        /// This method is available for backward compatibility with EF6, which required certain optimizations for the 'contains' operation.
        /// It simply returns the given expression,
        /// since EF Core has internal optimizations for the 'contains' operation.
        /// The expression is expected to be in format <c>item => ids.Contains(memberSelector)</c>.
        /// </summary>
        public static Expression<Func<T, bool>> OptimizeContains<T>(Expression<Func<T, bool>> expressionToOptimize)
        {
            return expressionToOptimize;
        }

        /// <summary>
        /// This method is available for backward compatibility with EF6, which required certain optimizations for the 'contains' operation.
        /// It simply returns the given expression,
        /// since EF Core has internal optimizations for the 'contains' operation.
        /// The expression is expected to be in format <c>item => ids.Contains(memberSelector)</c>.
        /// </summary>
        /// <remarks>
        /// This is an untyped version of <see cref="OptimizeContains{T}(Expression{Func{T, bool}})"/> method,
        /// for when it is not convenient the use the generic method.
        /// </remarks>
        public static Expression OptimizeContains(Expression expressionToOptimize)
        {
            return expressionToOptimize;
        }

        /// <summary>
        /// On an EF Core query, returns the predicate where each list of 200 or more IDs (Guid or nullable Guid elements)
        /// in a 'contains' operation is sent to the database as one collection parameter. Smaller lists, other element types,
        /// and queries that are not translated by EF Core keep the predicate unchanged.
        /// </summary>
        internal static Expression OptimizeContains(IQueryable query, Expression predicate, EfCoreOrmUtility ormUtility) =>
            // EF.Parameter throws if evaluated outside EF Core query translation, for example on a query of in-memory items.
            query.Provider is IAsyncQueryProvider
                ? new LargeIdListToCollectionParameterVisitor(ormUtility).Visit(predicate)
                : predicate;

        // Measured on SQL Server, simple queries: from about this count, one list is faster than EF Core's default translation (one parameter per ID),
        // and it avoids a separate SQL query plan for each padded list size.
        // A query on a complex view stays faster with one parameter per ID up to about 1000 IDs, but only while SQL Server reuses its plan.
        private const int MinIdCountForCollectionParameter = 200;

        private sealed class LargeIdListToCollectionParameterVisitor(EfCoreOrmUtility ormUtility) : ExpressionVisitor
        {
            protected override Expression VisitMethodCall(MethodCallExpression node)
            {
                var visited = (MethodCallExpression)base.VisitMethodCall(node);
                return visited switch
                {
                    { Method.Name: nameof(Enumerable.Contains), Object: null, Arguments: [var ids, var id] } => ReplaceLargeIdList(visited, ids, id),
                    { Method.Name: nameof(Enumerable.Contains), Object: { } ids, Arguments: [var id] } => ReplaceLargeIdList(visited, ids, id),
                    _ => visited,
                };
            }

            private MethodCallExpression ReplaceLargeIdList(MethodCallExpression contains, Expression ids, Expression id) => EvaluateClosureValue(ids) switch
            {
                // EF Core adds a query to the SQL as a subquery, and a small list as one parameter per ID.
                IQueryable or ICollection { Count: < MinIdCountForCollectionParameter } => contains,
                IEnumerable<Guid> values => CreateContains(values, id),
                IEnumerable<Guid?> values => CreateContains(values, id),
                _ => contains,
            };

            private MethodCallExpression CreateContains<TId>(IEnumerable<TId> ids, Expression id) =>
                Expression.Call(
                    typeof(Enumerable),
                    nameof(Enumerable.Contains),
                    [typeof(TId)],
                    Expression.Property(Expression.Constant(new IdsOnExecution<TId>(ids, ormUtility)), nameof(IdsOnExecution<TId>.Ids)),
                    id);
        }

        private sealed class IdsOnExecution<TId>(IEnumerable<TId> ids, EfCoreOrmUtility ormUtility)
        {
            /// <summary>
            /// EF Core reads this property on each execution of the query. The number of IDs in an unread sequence is known only then.
            /// </summary>
            public IEnumerable<TId> Ids
            {
                get
                {
                    var distinctIds = ids.Distinct().ToList();
                    return distinctIds.Count < MinIdCountForCollectionParameter
                        ? distinctIds
                        : ormUtility.CreateIdListQuery(distinctIds);
                }
            }
        }

        /// <summary>
        /// Returns the value of a closure member, which is the expression of a list captured in a lambda expression
        /// or created by <see cref="EfCoreOrmUtility.CreateContainsItemsExpression"/>. Returns null for any other expression,
        /// for example a list that is already wrapped in <see cref="EF.Parameter"/>.
        /// </summary>
        private static object EvaluateClosureValue(Expression expression) => expression switch
        {
            MemberExpression { Expression: ConstantExpression closure, Member: FieldInfo field } => field.GetValue(closure.Value),
            MemberExpression { Expression: ConstantExpression closure, Member: PropertyInfo property } => property.GetValue(closure.Value),
            UnaryExpression { NodeType: ExpressionType.Convert, Method: null } conversion => EvaluateClosureValue(conversion.Operand),
            _ => null,
        };
    }
}
