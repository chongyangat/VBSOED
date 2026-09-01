using System;
using System.Globalization;

namespace GameLogic
{
    /// <summary>
    /// 商品运动数据结构
    /// </summary>
    public struct ProductMovementData
    {
        public int productId;           // 商品ID
        public string productName;      // 商品名称
        public string timestamp;        // 采集时间戳 (yyyy-MM-dd HH:mm:ss.fff)
        public long timePcMs;            // PC Unix 时钟域时间戳（毫秒）
        
        // 位置信息
        public float posX, posY, posZ;  // 世界坐标位置
        
        // 旋转信息（欧拉角）
        public float rotX, rotY, rotZ;  // 世界坐标旋转

        /// <summary>
        /// 获取CSV表头
        /// </summary>
        public static string GetCsvHeader()
        {
            return "序号,采集时间,PC时间戳(ms),商品ID,商品名称,位置X,位置Y,位置Z,旋转X,旋转Y,旋转Z";
        }

        /// <summary>
        /// 转换为CSV行字符串
        /// </summary>
        /// <param name="index">序号</param>
        public string ToCsvLine(int index)
        {
            return string.Join(",", new[]
            {
                index.ToString(CultureInfo.InvariantCulture),
                EscapeCsv(timestamp),
                timePcMs.ToString(CultureInfo.InvariantCulture),
                productId.ToString(CultureInfo.InvariantCulture),
                EscapeCsv(productName),
                posX.ToString("F6", CultureInfo.InvariantCulture),
                posY.ToString("F6", CultureInfo.InvariantCulture),
                posZ.ToString("F6", CultureInfo.InvariantCulture),
                rotX.ToString("F6", CultureInfo.InvariantCulture),
                rotY.ToString("F6", CultureInfo.InvariantCulture),
                rotZ.ToString("F6", CultureInfo.InvariantCulture)
            });
        }

        private static string EscapeCsv(string value)
        {
            // ReplayCsvReader consumes one physical line per event. Keep arbitrary
            // Unity object names from accidentally splitting a ProductMovement row.
            string safe = (value ?? string.Empty)
                .Replace("\r\n", " ")
                .Replace('\r', ' ')
                .Replace('\n', ' ');
            if (safe.IndexOfAny(new[] { ',', '"' }) < 0)
            {
                return safe;
            }

            return "\"" + safe.Replace("\"", "\"\"") + "\"";
        }
    }
}
