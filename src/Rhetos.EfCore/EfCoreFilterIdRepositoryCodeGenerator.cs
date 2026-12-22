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

using Rhetos.Compiler;
using Rhetos.Dom.DefaultConcepts;
using Rhetos.Dsl;
using Rhetos.Dsl.DefaultConcepts;
using Rhetos.Extensibility;
using System.ComponentModel.Composition;

namespace Rhetos.EfCore
{
    /// <summary>
    /// Implements the Common.FilterId repository method CreateQueryableFilterIds for EF Core:
    /// returns the list of IDs, so that the generated <c>Filter(query, ids)</c> method filters with <see cref="IOrmUtility.WhereContains"/>
    /// instead of inserting the IDs into the Common.FilterId table.
    /// The list is not converted here, so that the computations can merge the ID lists of the old and the new items before filtering.
    /// </summary>
    [Export(typeof(IConceptCodeGenerator))]
    [ExportMetadata(MefProvider.Implements, typeof(DataStructureInfo))]
    [ExportMetadata(MefProvider.DependsOn, typeof(FilterIdRepositoryCodeGenerator))]
    public class EfCoreFilterIdRepositoryCodeGenerator : IConceptCodeGenerator
    {
        public void GenerateCode(IConceptInfo conceptInfo, ICodeBuilder codeBuilder)
        {
            var info = (DataStructureInfo)conceptInfo;

            if (FilterIdRepositoryCodeGenerator.IsFilterIdDataStructure(info))
                codeBuilder.InsertCode("return ids;\r\n            ", FilterIdRepositoryCodeGenerator.CreateQueryableFilterIdsTag);
        }
    }
}
