using System;
using System.Collections.Generic;
using System.Text;

namespace TestProductManager.Manual
{

    public sealed class BathyDetectChangesTests
    {
        /// <summary>
        /// Creates S-101 and S-57 ElectronicProducts for LalaLand and establishes
        /// an S-128 ProductMapping association from the S-101 product to the S-57 product.
        /// </summary>
        /// <remarks>
        /// This integration test writes persistent data to the configured S-128 geodatabase.
        /// It is intended to run once against a dedicated test database.
        /// </remarks>
        [Fact(Skip = "S-102 product changes.")]
        [Trait("Category", "Manual")]
        public async Task Test_Detect_Product_Changes() {
            ArcGIS.Core.Hosting.Host.Initialize();






        }
    }
}
