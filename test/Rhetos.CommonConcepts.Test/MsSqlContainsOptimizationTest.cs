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

using Microsoft.Data.SqlClient;
using Microsoft.Data.SqlClient.Server;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rhetos.CommonConcepts.Test.Mocks;
using Rhetos.CommonConcepts.Test.Tools;
using Rhetos.Dom.DefaultConcepts;
using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Linq.Expressions;
using System.Text.RegularExpressions;

namespace Rhetos.CommonConcepts.Test
{
    /// <summary>
    /// SQL Server implementation of <see cref="IOrmUtility.WhereContains"/> and <see cref="IOrmUtility.OptimizeContains(IQueryable, Expression)"/>,
    /// with the table-valued parameters that are created by <see cref="MsSqlOrmUtility"/>, and the option that is added by <see cref="MsSqlIdListInterceptor"/>.
    /// The SQL commands are created without connecting to the database.
    /// </summary>
    [TestClass]
    public class MsSqlContainsOptimizationTest
    {
        [TestMethod]
        public void WhereContainsSmallList()
        {
            var test = new IdListFixture();

            var command = CreateCommand(test.OrmUtility.WhereContains(test.DbContext.Items, CreateIds(199), item => item.ID));

            Assert.AreEqual(command.EfCoreText, command.Text);
            Assert.AreEqual(200, command.Parameters.Count); // EF Core default translation: one parameter per ID, padded to a multiple of 50 in this range.
        }

        [TestMethod]
        public void WhereContainsLargeList()
        {
            var test = new IdListFixture();
            var ids = CreateIds(200);

            var command = CreateCommand(test.OrmUtility.WhereContains(test.DbContext.Items, ids, item => item.ID));

            string expectedText =
                """
                SELECT [i].[ID], [i].[Name], [i].[ParentID]
                FROM [Items] AS [i]
                WHERE [i].[ID] IN (
                    SELECT [s].[Value]
                    FROM (
                        SELECT Value FROM @RhetosIdList
                    ) AS [s]
                )
                OPTION (RECOMPILE)
                """;
            Assert.AreEqual(expectedText.ReplaceLineEndings(), command.Text.ReplaceLineEndings());
            var parameter = command.Parameters.Single();
            Assert.AreEqual("RhetosIdList Structured Common.IdList", $"{parameter.ParameterName} {parameter.SqlDbType} {parameter.TypeName}");
            CollectionAssert.AreEqual(ids.Select(id => (Guid?)id).ToList(), ReadIds(parameter));
            CollectionAssert.AreEqual(ids.Select(id => (Guid?)id).ToList(), ReadIds(parameter), "The command may be executed again.");
        }

        [TestMethod]
        public void LargeListsInTwoQueries()
        {
            var test = new IdListFixture();

            var command1 = CreateCommand(test.OrmUtility.WhereContains(test.DbContext.Items, CreateIds(200), item => item.ID));
            var command2 = CreateCommand(test.OrmUtility.WhereContains(test.DbContext.Items, CreateIds(300), item => item.ID));

            Assert.AreEqual(command1.Text, command2.Text, "The same SQL text for any list.");
            Assert.AreEqual("200, 300", $"{ReadIds(command1.Parameters.Single()).Count}, {ReadIds(command2.Parameters.Single()).Count}");
        }

        [TestMethod]
        public void LargeListQueryIsCompiledOnce()
        {
            var test = new IdListFixture();
            // The tag separates this query from the same queries of other tests, in EF Core's shared cache of compiled queries.
            var query = test.DbContext.Items.TagWith(nameof(LargeListQueryIsCompiledOnce));

            foreach (int idCount in new[] { 200, 201, 300, 5000 })
                CreateCommand(test.OrmUtility.WhereContains(query, CreateIds(idCount), item => item.ID));

            Assert.AreEqual(1, test.DbContext.QueryCompilations.Count, string.Join(Environment.NewLine, test.DbContext.QueryCompilations));
        }

        [TestMethod]
        public void LargeListsInOnePredicate()
        {
            var test = new IdListFixture();
            var ids = CreateIds(200);
            var parentIds = CreateIds(200);
            var predicate = test.CreateGenericFilterPredicate(
                new PropertyFilter { Property = nameof(Item.ID), Operation = "In", Value = ids },
                new PropertyFilter { Property = nameof(Item.ParentID), Operation = "In", Value = parentIds });

            var command = CreateCommand(test.DbContext.Items.Where((Expression<Func<Item, bool>>)test.OrmUtility.OptimizeContains(test.DbContext.Items, predicate)));

            Assert.AreEqual(CreateExpectedText(command), command.Text);
            Assert.AreEqual(
                "WHERE [i].[ID] IN ( SELECT [s].[Value] FROM ( SELECT Value FROM @RhetosIdList ) AS [s] )"
                    + " AND [i].[ParentID] IN ( SELECT [s0].[Value] FROM ( SELECT Value FROM @RhetosIdList0 ) AS [s0] )",
                ReadWhereClause(command.EfCoreText));
            Assert.AreEqual("RhetosIdList, RhetosIdList0", string.Join(", ", command.Parameters.Select(parameter => parameter.ParameterName)));
            CollectionAssert.AreEqual(ids.Select(id => (Guid?)id).ToList(), ReadIds(command.Parameters[0]));
            CollectionAssert.AreEqual(parentIds.Select(id => (Guid?)id).ToList(), ReadIds(command.Parameters[1]));
        }

        [TestMethod]
        [DataRow("In", true, "WHERE [i].[ParentID] IN ( SELECT [s].[Value] FROM ( SELECT Value FROM @RhetosIdList ) AS [s] )")]
        [DataRow("NotIn", true, "WHERE [i].[ParentID] NOT IN ( SELECT [s].[Value] FROM ( SELECT Value FROM @RhetosIdList ) AS [s] )")]
        // With EF Core's null semantics (not the database null semantics), a nullable ID is compared in EXISTS.
        [DataRow("In", false, "WHERE EXISTS ( SELECT 1 FROM ( SELECT Value FROM @RhetosIdList ) AS [s] WHERE [s].[Value] = [i].[ParentID] OR ([s].[Value] IS NULL AND [i].[ParentID] IS NULL))")]
        [DataRow("NotIn", false, "WHERE NOT EXISTS ( SELECT 1 FROM ( SELECT Value FROM @RhetosIdList ) AS [s] WHERE [s].[Value] = [i].[ParentID] OR ([s].[Value] IS NULL AND [i].[ParentID] IS NULL))")]
        public void GenericInFilterWithDuplicates(string operation, bool useRelationalNulls, string expectedWhere)
        {
            var test = new IdListFixture(useRelationalNulls);
            var distinctIds = CreateIds(200).Select(id => (Guid?)id).ToList();
            var idsWithDuplicates = distinctIds.Concat(distinctIds.Take(10)).ToList();

            var command = CreateCommand(test.DbContext.Items.Where(test.CreateOptimizedGenericFilterPredicate(nameof(Item.ParentID), operation, idsWithDuplicates)));

            Assert.AreEqual(expectedWhere, ReadWhereClause(command.EfCoreText), command.EfCoreText);
            CollectionAssert.AreEqual(distinctIds, ReadIds(command.Parameters.Single()));
        }

        [TestMethod]
        [DataRow("In", true)]
        [DataRow("NotIn", true)]
        [DataRow("In", false)]
        [DataRow("NotIn", false)]
        public void GenericInFilterWithNull(string operation, bool useRelationalNulls)
        {
            var test = new IdListFixture(useRelationalNulls);
            var idsWithNull = CreateIds(200).Select(id => (Guid?)id).Append(null).ToList();

            var command = CreateCommand(test.DbContext.Items.Where(test.CreateOptimizedGenericFilterPredicate(nameof(Item.ParentID), operation, idsWithNull)));

            Assert.AreEqual(CreateExpectedText(command), command.Text);
            CollectionAssert.AreEqual(idsWithNull, ReadIds(command.Parameters.Single()));
        }

        [TestMethod]
        [DataRow(1, false)]
        [DataRow(199, false)]
        [DataRow(200, true)]
        public void DbContextIsResolvedOnlyWhenLargeListIsRead(int idCount, bool expectedResolved)
        {
            var test = new IdListFixture();

            var query = test.OrmUtility.WhereContains(test.DbContext.Items, CreateIds(idCount), item => item.ID);

            Assert.IsFalse(test.IsDbContextResolved, "After creating the query.");
            CreateCommand(query);
            Assert.AreEqual(expectedResolved, test.IsDbContextResolved, "After creating the command.");
        }

        [TestMethod]
        public void OtherCommandsAreNotChanged()
        {
            var items = new IdListFixture().DbContext.Items;
            var ids = CreateIds(2099); // More than the maximum number of parameters in a SQL Server command.

            var queries = new (string Name, IQueryable Query)[]
            {
                ("without parameters", items),
                ("plain Contains", items.Where(item => ids.Contains(item.ID))),
                ("EF.Parameter", items.Where(item => EF.Parameter(ids).Contains(item.ID))),
            };

            var changedQueries = queries
                .Select(query => (query.Name, Command: CreateCommand(query.Query)))
                .Where(query => query.Command.Text != query.Command.EfCoreText)
                .Select(query => query.Name);
            Assert.AreEqual("", string.Join(", ", changedQueries));
        }

        [TestMethod]
        [DataRow(CommandSource.LinqQuery, true)]
        [DataRow(CommandSource.ExecuteUpdate, true)] // The same value as the obsolete BulkUpdate. EF Core reports it for ExecuteDelete also.
        [DataRow((CommandSource)1000, true)] // A source that Rhetos does not know.
        [DataRow(CommandSource.FromSqlQuery, false)]
        [DataRow(CommandSource.ExecuteSqlRaw, false)]
        public void OptionIsAddedOnlyToCommandsGeneratedByEfCore(CommandSource commandSource, bool expectedOption)
        {
            var test = new IdListFixture();

            var command = CreateCommand(test.OrmUtility.WhereContains(test.DbContext.Items, CreateIds(200), item => item.ID), commandSource);

            Assert.AreEqual(expectedOption ? CreateExpectedText(command) : command.EfCoreText, command.Text);
        }

        [TestMethod]
        public void LargeListFilterOverRawSql()
        {
            var test = new IdListFixture();
            var query = test.OrmUtility.WhereContains(test.DbContext.Items.FromSqlRaw("SELECT * FROM Items"), CreateIds(200), item => item.ID);

            query.ToList();

            Assert.AreEqual(CreateExpectedText(CreateCommand(query)), test.DbContext.OfflineExecution.ExecutedText);
        }

        [TestMethod]
        public void LargeListNextToTheSameParameterNameInApplicationQuery()
        {
            var test = new IdListFixture();
            string RhetosIdList = "a"; // EF Core names the parameter by the variable.
            var query = test.DbContext.Items.Where(item => item.Name == RhetosIdList);

            var command = CreateCommand(test.OrmUtility.WhereContains(query, CreateIds(200), item => item.ID));

            Assert.AreEqual("@RhetosIdList, RhetosIdList0", string.Join(", ", command.Parameters.Select(parameter => parameter.ParameterName)));
            Assert.AreEqual(CreateExpectedText(command), command.Text);
        }

        [TestMethod]
        public void InMemoryQuery()
        {
            var test = new IdListFixture();
            var items = CreateIds(201).Select(id => new Item { ID = id }).ToList();
            var requestedItems = items.Take(200).ToList();

            var filtered = test.OrmUtility.WhereContains(items.AsQueryable(), requestedItems.Select(item => item.ID).ToList(), item => item.ID);

            CollectionAssert.AreEqual(requestedItems, filtered.ToList());
            Assert.IsFalse(test.IsDbContextResolved);
        }

        [TestMethod]
        public void StringList()
        {
            var test = new IdListFixture();
            var names = Enumerable.Range(0, 300).Select(index => "name" + index).ToList();

            var command = CreateCommand(test.DbContext.Items.Where(test.CreateOptimizedGenericFilterPredicate(nameof(Item.Name), "In", names)));

            Assert.AreEqual(command.EfCoreText, command.Text);
            Assert.AreEqual(300, command.Parameters.Count);
        }

        public class Item : IEntity
        {
            public Guid ID { get; set; }
            public Guid? ParentID { get; set; }
            public string Name { get; set; }
        }

        private static List<Guid> CreateIds(int count) =>
            Enumerable.Range(0, count).Select(_ => Guid.NewGuid()).ToList();

        /// <summary>
        /// The tested <see cref="MsSqlOrmUtility"/>, on an offline DbContext.
        /// </summary>
        private sealed class IdListFixture
        {
            private readonly Lazy<DbContext> _resolvedDbContext;

            public SqlServerDbContext DbContext { get; }
            public IOrmUtility OrmUtility { get; }
            public bool IsDbContextResolved => _resolvedDbContext.IsValueCreated;

            public IdListFixture(bool useRelationalNulls = true)
            {
                DbContext = new SqlServerDbContext(useRelationalNulls);
                _resolvedDbContext = new Lazy<DbContext>(() => DbContext);
                OrmUtility = new MsSqlOrmUtility(_resolvedDbContext);
            }

            public Expression<Func<Item, bool>> CreateGenericFilterPredicate(params PropertyFilter[] filters) =>
                Factory.CreateGenericFilterHelper(new DataStructureReadParametersStub(), OrmUtility).ToExpression<Item>(filters);

            public Expression<Func<Item, bool>> CreateOptimizedGenericFilterPredicate(string property, string operation, object values) =>
                (Expression<Func<Item, bool>>)OrmUtility.OptimizeContains(
                    DbContext.Items,
                    CreateGenericFilterPredicate(new PropertyFilter { Property = property, Operation = operation, Value = values }));
        }

        /// <summary>
        /// Translates queries to SQL without connecting to the database.
        /// </summary>
        private sealed class SqlServerDbContext(bool useRelationalNulls) : DbContext
        {
            public DbSet<Item> Items => Set<Item>();

            public OfflineExecutionInterceptor OfflineExecution { get; } = new();

            /// <summary>
            /// EF Core's log entries, one for each query that was not found in the cache of compiled queries.
            /// </summary>
            public List<string> QueryCompilations { get; } = [];

            protected override void OnConfiguring(DbContextOptionsBuilder optionsBuilder) =>
                optionsBuilder
                    .UseSqlServer("Server=NotConnected", sqlServer => sqlServer.UseRelationalNulls(useRelationalNulls))
                    .AddInterceptors(new MsSqlIdListInterceptor(), OfflineExecution)
                    .LogTo(QueryCompilations.Add, new[] { CoreEventId.QueryCompilationStarting });
        }

        /// <summary>
        /// Lets EF Core execute a query, with its own <see cref="CommandSource"/>, without connecting to the database. The query returns no records.
        /// </summary>
        private sealed class OfflineExecutionInterceptor : DbCommandInterceptor, IDbConnectionInterceptor
        {
            public string ExecutedText { get; private set; }

            public InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData, InterceptionResult result) =>
                InterceptionResult.Suppress();

            public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
            {
                ExecutedText = command.CommandText;
                return InterceptionResult<DbDataReader>.SuppressWithResult(new DataTable().CreateDataReader());
            }
        }

        /// <param name="EfCoreText">The command text generated by EF Core.</param>
        /// <param name="Text">The command text after <see cref="MsSqlIdListInterceptor"/>, as it is sent to the database.</param>
        private sealed record SentCommand(string EfCoreText, string Text, List<SqlParameter> Parameters);

        /// <summary>
        /// EF Core calls the interceptors only when it executes the command, so the interceptor is called here directly.
        /// </summary>
        private static SentCommand CreateCommand(IQueryable query, CommandSource commandSource = CommandSource.LinqQuery)
        {
            using var command = query.CreateDbCommand();
            string efCoreText = command.CommandText;
            var eventData = new CommandEndEventData(
                eventDefinition: null,
                messageGenerator: null,
                connection: command.Connection,
                command: command,
                logCommandText: efCoreText,
                context: null,
                executeMethod: DbCommandMethod.ExecuteReader,
                commandId: Guid.Empty,
                connectionId: Guid.Empty,
                async: false,
                logParameterValues: false,
                startTime: default,
                duration: default,
                commandSource: commandSource);
            string text = new MsSqlIdListInterceptor().CommandInitialized(eventData, command).CommandText;
            return new SentCommand(efCoreText, text, command.Parameters.Cast<SqlParameter>().ToList());
        }

        /// <summary>
        /// The option is added once, for any number of lists, after the text generated by EF Core, which is not changed.
        /// </summary>
        private static string CreateExpectedText(SentCommand command) =>
            command.EfCoreText + "\nOPTION (RECOMPILE)";

        private static List<Guid?> ReadIds(SqlParameter parameter) =>
            ((IEnumerable<SqlDataRecord>)parameter.Value)
                .Select(record => record.IsDBNull(0) ? (Guid?)null : record.GetGuid(0))
                .ToList();

        /// <summary>
        /// Returns the WHERE clause in one line.
        /// </summary>
        private static string ReadWhereClause(string sql) =>
            Regex.Replace(sql[sql.IndexOf("WHERE", StringComparison.Ordinal)..], @"\s+", " ").Trim();
    }
}