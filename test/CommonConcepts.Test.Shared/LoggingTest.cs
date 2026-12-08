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
using System.Text;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rhetos.Utilities;
using Rhetos.TestCommon;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Rhetos.Configuration.Autofac;
using Rhetos.Dom.DefaultConcepts;
using CommonConcepts.Test.Helpers;

namespace CommonConcepts.Test
{
    [TestClass]
    public class LoggingTest
    {
        [TestMethod]
        public void DeleteIntegerStringDataTime()
        {
            using (var scope = TestScope.Create())
            {
                var repository = scope.Resolve<Common.DomRepository>();

                var newItem = new TestLogging.Simple { ID = Guid.NewGuid(), Count = -2, Name = "abc", Created = DateTime.Now };
                repository.TestLogging.Simple.Insert(new[] { newItem });

                var logRecord = repository.Common.Log.Query().Where(log => log.ItemId == newItem.ID && log.Action == "Insert").SingleOrDefault();
                Assert.IsNotNull(logRecord, "There should be 'Insert' record in the log.");
                Assert.AreEqual("", logRecord.Description);

                repository.TestLogging.Simple.Delete(new[] { newItem });

                logRecord = repository.Common.Log.Query().Where(log => log.ItemId == newItem.ID && log.Action == "Delete").SingleOrDefault();
                Assert.IsNotNull(logRecord, "There should be 'Delete' record in the log.");

                Assert.AreEqual(SqlUtility.UserContextInfoText(scope.Resolve<IUserInfo>()), logRecord.ContextInfo);
                Assert.IsTrue(scope.Resolve<IUserInfo>().IsUserRecognized);
                TestUtility.AssertContains(logRecord.ContextInfo, scope.Resolve<IUserInfo>().UserName);
                TestUtility.AssertContains(logRecord.ContextInfo, scope.Resolve<IUserInfo>().Workstation);

                var now = scope.Resolve<ISqlUtility>().GetDatabaseTime(scope.Resolve<ISqlExecuter>());
                Assert.IsTrue(logRecord.Created.Value.Subtract(now).TotalSeconds < 5);

                Assert.AreEqual("TestLogging.Simple", logRecord.TableName);

                Assert.IsTrue(!string.IsNullOrWhiteSpace(logRecord.UserName));
                Assert.IsTrue(!string.IsNullOrWhiteSpace(logRecord.Workstation));

                // Description is XML:
                var xmlText = @"<?xml version=""1.0"" encoding=""UTF-16""?>" + Environment.NewLine + logRecord.Description;
                Console.WriteLine(xmlText);
                var xdoc = XDocument.Parse(xmlText);
                Console.WriteLine(string.Join(", ", xdoc.Root.Attributes().Select(a => a.Name + ":" + a.Value)));

                var logCount = int.Parse(xdoc.Root.Attribute("Count").Value);
                Assert.AreEqual(newItem.Count, logCount);

                var logName = xdoc.Root.Attribute("Name").Value;
                Assert.AreEqual(newItem.Name, logName);

                var logCreated = DateTime.Parse(xdoc.Root.Attribute("Created").Value);
                Assert.IsTrue(Math.Abs(newItem.Created.Value.Subtract(logCreated).TotalMilliseconds) <= 1000, "Error made by converting DataTime to XML should be less than a second.");
            }
        }

        [TestMethod]
        public void SpecialCharacters()
        {
            using (var scope = TestScope.Create())
            {
                var repository = scope.Resolve<Common.DomRepository>();

                var newItem = new TestLogging.Simple { ID = Guid.NewGuid(), Name = @"<>'""&;[]\\//()čćšđžČĆŠĐŽ]]>" };
                repository.TestLogging.Simple.Insert(new[] { newItem });

                var logRecord = repository.Common.Log.Query().Where(log => log.ItemId == newItem.ID && log.Action == "Insert").SingleOrDefault();
                Assert.IsNotNull(logRecord, "There should be an 'Insert' record in the log.");
                Assert.AreEqual("", logRecord.Description);

                repository.TestLogging.Simple.Delete(new[] { newItem });

                logRecord = repository.Common.Log.Query().Where(log => log.ItemId == newItem.ID && log.Action == "Delete").SingleOrDefault();
                Assert.IsNotNull(logRecord, "There should be a 'Delete' record in the log.");

                var xmlText = @"<?xml version=""1.0"" encoding=""UTF-16""?>" + Environment.NewLine + logRecord.Description;
                Console.WriteLine(xmlText);
                var xdoc = XDocument.Parse(xmlText);
                Console.WriteLine(string.Join(", ", xdoc.Root.Attributes().Select(a => a.Name + ":" + a.Value)));

                var logName = xdoc.Root.Attribute("Name").Value;
                Assert.AreEqual(newItem.Name, logName);
            }
        }

        [TestMethod]
        public void UpdatedOldNullValues()
        {
            using (var scope = TestScope.Create())
            {
                var repository = scope.Resolve<Common.DomRepository>();

                var newItem = new TestLogging.Simple { ID = Guid.NewGuid(), Count = null, Name = null, Created = null };
                repository.TestLogging.Simple.Insert(new[] { newItem });

                var logRecord = repository.Common.Log.Query().Where(log => log.ItemId == newItem.ID && log.Action == "Insert").SingleOrDefault();
                Assert.IsNotNull(logRecord, "There should be an 'Insert' record in the log.");
                Assert.AreEqual("", logRecord.Description);

                newItem.Count = 2;
                newItem.Name = "abc";
                newItem.Created = DateTime.Now;
                repository.TestLogging.Simple.Update(new[] { newItem });

                logRecord = repository.Common.Log.Query().Where(log => log.ItemId == newItem.ID && log.Action == "Update").SingleOrDefault();
                Assert.IsNotNull(logRecord, "There should be an 'Update' record in the log.");

                var xmlText = @"<?xml version=""1.0"" encoding=""UTF-16""?>" + Environment.NewLine + logRecord.Description;
                Console.WriteLine(xmlText);
                var xdoc = XDocument.Parse(xmlText);
                Console.WriteLine(string.Join(", ", xdoc.Root.Attributes().Select(a => a.Name + ":" + a.Value)));

                Assert.IsTrue(IsNullOrEmpty(xdoc.Root.Attribute("Count")));
                Assert.IsTrue(IsNullOrEmpty(xdoc.Root.Attribute("Name")));
                Assert.IsTrue(IsNullOrEmpty(xdoc.Root.Attribute("Created")));
            }
        }

        private static bool IsNullOrEmpty(XAttribute attribute)
        {
            // Attributes in XML cannot store null values
            return attribute == null || attribute.Value == "";
        }

        [TestMethod]
        public void DeleteOldNullValues()
        {
            using (var scope = TestScope.Create())
            {
                var repository = scope.Resolve<Common.DomRepository>();

                var newItem = new TestLogging.Simple { ID = Guid.NewGuid(), Count = null, Name = null, Created = null };
                repository.TestLogging.Simple.Insert(new[] { newItem });

                var logRecord = repository.Common.Log.Query().Where(log => log.ItemId == newItem.ID && log.Action == "Insert").SingleOrDefault();
                Assert.IsNotNull(logRecord, "There should be an 'Insert' record in the log.");
                Assert.AreEqual("", logRecord.Description);

                newItem.Count = 2;
                newItem.Name = "abc";
                newItem.Created = DateTime.Now;
                repository.TestLogging.Simple.Delete(new[] { newItem });

                logRecord = repository.Common.Log.Query().Where(log => log.ItemId == newItem.ID && log.Action == "Delete").SingleOrDefault();
                Assert.IsNotNull(logRecord, "There should be a 'Delete' record in the log.");

                var xmlText = @"<?xml version=""1.0"" encoding=""UTF-16""?>" + Environment.NewLine + logRecord.Description;
                Console.WriteLine(xmlText);
                var xdoc = XDocument.Parse(xmlText);
                Console.WriteLine(string.Join(", ", xdoc.Root.Attributes().Select(a => a.Name + ":" + a.Value)));

                Assert.IsTrue(IsNullOrEmpty(xdoc.Root.Attribute("Count")));
                Assert.IsTrue(IsNullOrEmpty(xdoc.Root.Attribute("Name")));
                Assert.IsTrue(IsNullOrEmpty(xdoc.Root.Attribute("Created")));
            }
        }

        [TestMethod]
        public void SqlChangeID()
        {
            using (var scope = TestScope.Create())
            {
                var repository = scope.Resolve<Common.DomRepository>();

                var id1 = Guid.NewGuid();
                var id2 = Guid.NewGuid();

                scope.Resolve<ISqlExecuter>().ExecuteSql(new[]
                    {
                        "DELETE FROM TestLogging.Complex",
                        "DELETE FROM TestLogging.Simple",
                        "INSERT INTO TestLogging.Simple (ID, Name) VALUES (" + scope.Resolve<ISqlUtility>().QuoteGuid(id1) + ", 'abc')",
                        "UPDATE TestLogging.Simple SET ID = " + scope.Resolve<ISqlUtility>().QuoteGuid(id2)
                    });

                var actual = repository.Common.Log.Query().Where(log => new Guid?[] { id1, id2 }.Contains(log.ItemId)).ToArray();

                var expected = new[]
                {
                    new Common.Log { ItemId = id1, Action = "Delete", Description = "...abc..." },
                    new Common.Log { ItemId = id1, Action = "Insert", Description = "..." },
                    new Common.Log { ItemId = id2, Action = "Insert", Description = "..." },
                };

                Func<Common.Log[], string> report = logRecords =>
                    TestUtility.DumpSorted(logRecords, log => log.ItemId.ToString() + " " + log.Action + " " + log.Description.Contains("abc"));

                Assert.AreEqual(report(expected), report(actual));
            }
        }

        [TestMethod]
        public void Complex()
        {
            using (var scope = TestScope.Create())
            {
                scope.Resolve<ISqlExecuter>().ExecuteSql(new[]
                    {
                        "DELETE FROM TestLogging.Complex",
                        "DELETE FROM TestLogging.Simple",
                    });
                var repository = scope.Resolve<Common.DomRepository>();
                var id = Guid.NewGuid();

                var simple = new TestLogging.Simple { ID = Guid.NewGuid() };
                repository.TestLogging.Simple.Insert(new[] { simple });

                var complex = new TestLogging.Complex
                {
                    bi = new byte[] { 1, 2, 3 },
                    bo = true,
                    da = new DateTime(2001, 2, 3),
                    t = new DateTime(2001, 2, 3, 4, 5, 6),
                    de = 123.4567m,
                    g = Guid.NewGuid(),
                    ls = "abc",
                    m = 11.22m,
                    rID = simple.ID
                };
                repository.TestLogging.Complex.Insert(new[] { complex });
                complex.ls = "def";
                repository.TestLogging.Complex.Update(new[] { complex });
                repository.TestLogging.Complex.Delete(new[] { complex });

                var ids = new Guid?[] { simple.ID, complex.ID };

                var ins = repository.Common.Log.Query().Where(log => log.TableName == "TestLogging.Complex" && log.Action == "Insert" && ids.Contains(log.ItemId)).Single();
                var upd = repository.Common.Log.Query().Where(log => log.TableName == "TestLogging.Complex" && log.Action == "Update" && ids.Contains(log.ItemId)).Single();
                var del = repository.Common.Log.Query().Where(log => log.TableName == "TestLogging.Complex" && log.Action == "Delete" && ids.Contains(log.ItemId)).Single();

                Assert.AreEqual("", ins.Description);
                Assert.AreEqual(@"<PREVIOUS ls=""abc"" />", upd.Description);

                Console.WriteLine(del.Description);

                var description = del.Description.Split(' ').OrderBy(x => x).ToList();
                Assert.AreEqual(@"/>", description[0]);
                Assert.AreEqual(@"<PREVIOUS", description[1]);
                Assert.AreEqual(@"bi=""0x010203""", description[2]);
                Assert.AreEqual(@"bo=""1""", description[3]);
                Assert.AreEqual(@"da=""2001-02-03""", description[4]);
                Assert.IsTrue(new Regex(@"^de=""123\.45670*""$").IsMatch(description[5]));// optional additional zeros
                Assert.AreEqual(@"g=""" + scope.Resolve<ISqlUtility>().GuidToString(complex.g.Value) + @"""", description[6]);
                Assert.AreEqual(@"ls=""def""", description[7]);
                Assert.AreEqual(@"m=""11.2200""", description[8]);
                Assert.AreEqual(@"rID=""" + scope.Resolve<ISqlUtility>().GuidToString(simple.ID) + @"""", description[9]);
                Assert.IsTrue(new Regex(@"^t=""2001-02-03T04:05:06(.0+)?""$").IsMatch(description[10]));// optional milliseconds
            }
        }

        [TestMethod]
        public void RelatedItemsOnInsertUpdateDelete()
        {
            using (var scope = TestScope.Create())
            {
                var repository = scope.Resolve<Common.DomRepository>();

                var s1 = new TestLogging.Simple { ID = Guid.NewGuid() };
                var s2 = new TestLogging.Simple { ID = Guid.NewGuid() };
                repository.TestLogging.Simple.Insert(new[] { s1, s2 });

                // r is a Detail reference, r2 has an explicit RelatedItem, r3 is not a related item.
                var complex = new TestLogging.Complex { ID = Guid.NewGuid(), rID = s1.ID, r2ID = s1.ID, r3ID = s1.ID };
                repository.TestLogging.Complex.Insert(new[] { complex });
                complex.rID = s2.ID;
                complex.r3ID = s2.ID;
                repository.TestLogging.Complex.Update(new[] { complex });
                repository.TestLogging.Complex.Delete(new[] { complex });

                var itemNames = new Dictionary<Guid, string> { { s1.ID, "s1" }, { s2.ID, "s2" }, { complex.ID, "c" } };

                var expected = new[]
                {
                    "Insert testlogging.simple s1",
                    "Insert testlogging.simple s2",
                    "Insert testlogging.complex c",
                    "Insert testlogging.complex c -> Detail testlogging.simple s1",
                    "Insert testlogging.complex c -> SomeReference testlogging.simple s1",
                    "Update testlogging.complex c",
                    "Update testlogging.complex c -> Detail testlogging.simple s1",
                    "Update testlogging.complex c -> Detail testlogging.simple s2",
                    "Update testlogging.complex c -> SomeReference testlogging.simple s1",
                    "Delete testlogging.complex c",
                    "Delete testlogging.complex c -> Detail testlogging.simple s2",
                    "Delete testlogging.complex c -> SomeReference testlogging.simple s1",
                };

                Assert.AreEqual(TestUtility.DumpSorted(expected), ReportLogsWithRelatedItems(repository, itemNames));
            }
        }

        [TestMethod]
        public void RelatedItemFromExtension()
        {
            using (var scope = TestScope.Create())
            {
                var repository = scope.Resolve<Common.DomRepository>();

                var baseItem = new TestLogging.Base { ID = Guid.NewGuid(), Name = "b" };
                repository.TestLogging.Base.Insert(new[] { baseItem });

                var extension = new TestLogging.Extension { ID = baseItem.ID, Name = "e1" };
                repository.TestLogging.Extension.Insert(new[] { extension });
                extension.Name = "e2";
                repository.TestLogging.Extension.Update(new[] { extension });
                repository.TestLogging.Extension.Delete(new[] { extension });

                var itemNames = new Dictionary<Guid, string> { { baseItem.ID, "b" } };

                var expected = new[]
                {
                    "Insert testlogging.base b",
                    "Insert testlogging.extension b",
                    "Insert testlogging.extension b -> Extension testlogging.base b",
                    "Update testlogging.extension b",
                    "Update testlogging.extension b -> Extension testlogging.base b",
                    "Delete testlogging.extension b",
                    "Delete testlogging.extension b -> Extension testlogging.base b",
                };

                Assert.AreEqual(TestUtility.DumpSorted(expected), ReportLogsWithRelatedItems(repository, itemNames));
            }
        }

        [TestMethod]
        public void MultiRowStatements()
        {
            using (var scope = TestScope.Create())
            {
                var repository = scope.Resolve<Common.DomRepository>();
                var sqlUtility = scope.Resolve<ISqlUtility>();

                var s1 = new TestLogging.Simple { ID = Guid.NewGuid() };
                var s2 = new TestLogging.Simple { ID = Guid.NewGuid() };
                repository.TestLogging.Simple.Insert(new[] { s1, s2 });

                var c1 = Guid.NewGuid();
                var c2 = Guid.NewGuid();
                var c3 = Guid.NewGuid();
                string Quote(Guid id) => sqlUtility.QuoteGuid(id);

                // Each statement changes several rows, so the logging trigger fires once for all of them.
                scope.Resolve<ISqlExecuter>().ExecuteSql(new[]
                    {
                        $"INSERT INTO TestLogging.Complex (ID, ls, rID, r2ID) VALUES ({Quote(c1)}, 'a', {Quote(s1.ID)}, {Quote(s1.ID)}), ({Quote(c2)}, 'b', {Quote(s1.ID)}, NULL), ({Quote(c3)}, 'c', {Quote(s1.ID)}, {Quote(s2.ID)})",
                        $"UPDATE TestLogging.Complex SET rID = CASE WHEN ID = {Quote(c1)} THEN {Quote(s2.ID)} WHEN ID = {Quote(c3)} THEN NULL ELSE rID END, ls = CASE WHEN ID = {Quote(c2)} THEN 'bb' ELSE ls END WHERE ID IN ({Quote(c1)}, {Quote(c2)}, {Quote(c3)})",
                        $"DELETE FROM TestLogging.Complex WHERE ID IN ({Quote(c1)}, {Quote(c2)}, {Quote(c3)})",
                    });

                var itemNames = new Dictionary<Guid, string> { { s1.ID, "s1" }, { s2.ID, "s2" }, { c1, "c1" }, { c2, "c2" }, { c3, "c3" } };

                var expected = new[]
                {
                    "Insert testlogging.simple s1",
                    "Insert testlogging.simple s2",
                    "Insert testlogging.complex c1",
                    "Insert testlogging.complex c1 -> Detail testlogging.simple s1",
                    "Insert testlogging.complex c1 -> SomeReference testlogging.simple s1",
                    "Insert testlogging.complex c2",
                    "Insert testlogging.complex c2 -> Detail testlogging.simple s1",
                    "Insert testlogging.complex c3",
                    "Insert testlogging.complex c3 -> Detail testlogging.simple s1",
                    "Insert testlogging.complex c3 -> SomeReference testlogging.simple s2",
                    "Update testlogging.complex c1",
                    "Update testlogging.complex c1 -> Detail testlogging.simple s1",
                    "Update testlogging.complex c1 -> Detail testlogging.simple s2",
                    "Update testlogging.complex c1 -> SomeReference testlogging.simple s1",
                    "Update testlogging.complex c2",
                    "Update testlogging.complex c2 -> Detail testlogging.simple s1",
                    "Update testlogging.complex c3",
                    "Update testlogging.complex c3 -> Detail testlogging.simple s1",
                    "Update testlogging.complex c3 -> SomeReference testlogging.simple s2",
                    "Delete testlogging.complex c1",
                    "Delete testlogging.complex c1 -> Detail testlogging.simple s2",
                    "Delete testlogging.complex c1 -> SomeReference testlogging.simple s1",
                    "Delete testlogging.complex c2",
                    "Delete testlogging.complex c2 -> Detail testlogging.simple s1",
                    "Delete testlogging.complex c3",
                    "Delete testlogging.complex c3 -> SomeReference testlogging.simple s2",
                };

                Assert.AreEqual(TestUtility.DumpSorted(expected), ReportLogsWithRelatedItems(repository, itemNames));
            }
        }

        [TestMethod]
        public void UpdateWithoutChanges()
        {
            using (var scope = TestScope.Create())
            {
                var repository = scope.Resolve<Common.DomRepository>();

                var simple = new TestLogging.Simple { ID = Guid.NewGuid(), Count = 1, Name = "abc", Created = new DateTime(2001, 2, 3) };
                repository.TestLogging.Simple.Insert(new[] { simple });

                scope.Resolve<ISqlExecuter>().ExecuteSql(new[]
                    {
                        "UPDATE TestLogging.Simple SET Name = Name WHERE ID = " + scope.Resolve<ISqlUtility>().QuoteGuid(simple.ID),
                    });

                var update = repository.Common.Log.Query().Where(log => log.ItemId == simple.ID && log.Action == "Update").Single();
                Assert.AreEqual("<PREVIOUS />", update.Description);
            }
        }

        [TestMethod]
        public void TriggerUsesTableVariable()
        {
            using (var scope = TestScope.Create())
            {
                TestUtility.CheckDatabaseAvailability(scope, "MsSql");

                var triggerDefinitions = new Dictionary<string, string>();
                scope.Resolve<ISqlExecuter>().ExecuteReader(
                    "SELECT t.name, m.definition FROM sys.triggers t JOIN sys.sql_modules m ON m.object_id = t.object_id"
                        + " WHERE t.object_id IN (OBJECT_ID('TestLogging.trg_Simple_Logging'), OBJECT_ID('TestLogging.trg_Complex_Logging'))",
                    reader => triggerDefinitions.Add(reader.GetString(0), reader.GetString(1)));

                Assert.AreEqual("trg_Complex_Logging, trg_Simple_Logging", TestUtility.DumpSorted(triggerDefinitions.Keys));
                foreach (var definition in triggerDefinitions.Values)
                {
                    TestUtility.AssertContains(definition, "DECLARE @log TABLE");
                    TestUtility.AssertNotContains(definition, "#log");
                }
            }
        }

        private static string ReportLogsWithRelatedItems(Common.DomRepository repository, Dictionary<Guid, string> itemNames)
        {
            var itemIds = itemNames.Keys.Select(id => (Guid?)id).ToArray();
            var logs = repository.Common.Log.Query()
                .Where(log => itemIds.Contains(log.ItemId))
                .ToList();

            var logIds = logs.Select(log => (Guid?)log.ID).ToArray();
            var relatedItems = repository.Common.LogRelatedItem.Query()
                .Where(item => logIds.Contains(item.LogID))
                .ToList();

            // Table names are compared in lowercase because PostgreSQL generates lowercase identifiers.
            var logReports = logs.ToDictionary(log => log.ID, log => log.Action + " " + log.TableName.ToLowerInvariant() + " " + itemNames[log.ItemId.Value]);
            var relatedItemReports = relatedItems.Select(item => logReports[item.LogID.Value] + " -> " + item.Relation + " " + item.TableName.ToLowerInvariant() + " " + itemNames[item.ItemId.Value]);

            return TestUtility.DumpSorted(logReports.Values.Concat(relatedItemReports));
        }
    }
}
