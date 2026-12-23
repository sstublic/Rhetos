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
        public static IQueryable<T> WhereContains<T>(this IQueryable<T> query, List<Guid> ids, Expression<Func<T, Guid>> memberSelector) =>
            WhereContains(query, ids, memberSelector, CreateCollectionParameterContains);

        /// <summary>
        /// Returns <c>query.Where(item => ids.Contains(memberSelector))</c>, where <paramref name="sendLargeIdList"/>
        /// replaces the 'contains' operation if the list has 200 or more IDs.
        /// </summary>
        internal static IQueryable<T> WhereContains<T>(
            IQueryable<T> query,
            List<Guid> ids,
            Expression<Func<T, Guid>> memberSelector,
            Func<MethodCallExpression, Expression, ICollection, Expression, Expression> sendLargeIdList)
        {
            Expression<Func<List<Guid>>> idsLambda = () => ids;
            var idsContainsExpression = (Expression<Func<T, bool>>)Expression.Lambda(
                Expression.Call(
                    idsLambda.Body,
                    ListOfGuidContainsMethod,
                    memberSelector.Body),
                memberSelector.Parameters.Single());
            return query.Where((Expression<Func<T, bool>>)OptimizeContains(query, idsContainsExpression, sendLargeIdList));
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
        /// On an EF Core query, returns the predicate where <paramref name="sendLargeIdList"/> replaces each 'contains' operation
        /// on a list of 200 or more IDs (Guid or nullable Guid elements). Smaller lists, other element types,
        /// and queries that are not translated by EF Core keep the predicate unchanged.
        /// </summary>
        /// <param name="sendLargeIdList">
        /// Receives the 'contains' operation, the list expression, the list, and the ID expression,
        /// and returns the 'contains' operation that reads the list on the database side.
        /// </param>
        internal static Expression OptimizeContains(
            IQueryable query,
            Expression predicate,
            Func<MethodCallExpression, Expression, ICollection, Expression, Expression> sendLargeIdList) =>
            // EF.Parameter throws if evaluated outside EF Core query translation, for example on a query of in-memory items.
            query.Provider is IAsyncQueryProvider
                ? new LargeIdListContainsVisitor(sendLargeIdList).Visit(predicate)
                : predicate;

        // Measured on SQL Server: below this count, EF Core's default translation (one parameter per ID) is faster on warm queries.
        // From this count, one collection parameter is faster, and avoids a separate SQL query plan for each padded list size.
        // The temporary table in Rhetos.MsSql uses the same count: with 500 instead, a save of 240 records was slower, because of the time to send the parameters.
        private const int MinIdCountForCollectionParameter = 200;

        private sealed class LargeIdListContainsVisitor(
            Func<MethodCallExpression, Expression, ICollection, Expression, Expression> sendLargeIdList) : ExpressionVisitor
        {
            protected override Expression VisitMethodCall(MethodCallExpression node)
            {
                var visited = (MethodCallExpression)base.VisitMethodCall(node);
                return visited switch
                {
                    { Method.Name: nameof(Enumerable.Contains), Object: null, Arguments: [var list, var id] } when EvaluateLargeIdList(list, id.Type) is { } ids
                        => sendLargeIdList(visited, list, ids, id),
                    { Method.Name: nameof(Enumerable.Contains), Object: { } list, Arguments: [var id] } when EvaluateLargeIdList(list, id.Type) is { } ids
                        => sendLargeIdList(visited, list, ids, id),
                    _ => visited,
                };
            }
        }

        /// <summary>
        /// Returns the list of 200 or more IDs from the list expression, or null if the list is smaller, has other element types,
        /// or is not a captured variable.
        /// </summary>
        private static ICollection EvaluateLargeIdList(Expression list, Type idType) =>
            (idType == typeof(Guid) || idType == typeof(Guid?))
            && EvaluateClosureValue(list) is ICollection { Count: >= MinIdCountForCollectionParameter } ids
                ? ids
                : null;

        /// <summary>
        /// Returns the 'contains' operation where the list is sent to the database as one collection parameter
        /// (SQL Server: a JSON parameter with OPENJSON, PostgreSQL: an array parameter).
        /// </summary>
        internal static Expression CreateCollectionParameterContains(MethodCallExpression contains, Expression list, ICollection ids, Expression id) =>
            contains.Object == null
                ? contains.Update(null, [CreateCollectionParameter(list), id])
                : contains.Update(CreateCollectionParameter(list), [id]);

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

        private static MethodCallExpression CreateCollectionParameter(Expression list) =>
            Expression.Call(EFParameterMethod.MakeGenericMethod(list.Type), list);

        static readonly MethodInfo EFParameterMethod = typeof(EF).GetMethod(nameof(EF.Parameter));
    }
}
