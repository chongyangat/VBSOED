using System;
using System.Collections.Generic;

namespace GameLogic
{
    // Display names from the initialized supermarket inventory. Study targets use
    // the wording on the participant's cue. The prefab SKU remains the identity.
    public static class EyeProductCatalog
    {
        private static readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "AdGai", "AD钙" },
            { "Aoliao_nailao", "奥利奥奶酪风味" },
            { "Aoliao_shengri", "奥利奥生日蛋糕风味" },
            { "Aoliao_yuanwei", "奥利奥原味" },
            { "BaiChun_caomei", "百醇草莓香草味" },
            { "BaiChun_hongjiu", "百醇红酒巧克力味" },
            { "BaiChun_qiaokeli", "百醇巧克力味" },
            { "BaiChun_tilamisu", "百醇提拉米苏味" },
            { "BaiChun_zhenren", "百醇榛仁巧克力味" },
            { "Baishi", "百事可乐" },
            { "Baixiang_laniurou", "白象汤好喝辣牛肉汤面" },
            { "Baixiang_laomuji", "白象汤好喝老母鸡汤面" },
            { "Baixiang_yangrou", "白象汤好喝羊肉汤面" },
            { "Baixiang_zhugu", "白象汤好喝招牌猪骨汤面" },
            { "BingHongCha", "康师傅冰红茶" },
            { "BingTangXueLi", "康师傅冰糖雪梨" },
            { "DaJiao", "大窑橙诺" },
            { "DaJiao_Hong", "大窑嘉宾" },
            { "DaJiao_lv", "大窑冰畅" },
            { "DongFangBaicha", "东方树叶白茶" },
            { "DongFangPuer", "东方树叶青柑普洱" },
            { "DongFangWulong", "东方树叶黑乌龙" },
            { "DongPeng", "东鹏特饮" },
            { "DouNai", "维他奶豆奶" },
            { "Fenda", "芬达罐装" },
            { "HaerBin", "哈尔滨啤酒" },
            { "HongNiu", "红牛" },
            { "Kele", "可口可乐罐装" },
            { "KeleP1", "可口可乐瓶装模型P1" },
            { "KeleP2", "可口可乐瓶装模型P2" },
            { "KeleP4", "可口可乐瓶装模型P4" },
            { "LeShiD_huanggua", "乐事黄瓜味袋装" },
            { "LeShiD_qingning", "乐事青柠味袋装" },
            { "LeShiD_yuanwei", "乐事原味袋装" },
            { "LeShi_heijiao", "乐事无限黑椒类口味" },
            { "LeShi_huanggua", "乐事无限黄瓜味" },
            { "LeShi_kaorou", "乐事无限烤肉类口味" },
            { "LeShi_qingning", "乐事无限青柠味" },
            { "LeShi_tudou", "乐事无限原味" },
            { "Liziyuan", "李子园甜牛奶饮品" },
            { "MeiZhiYuan", "美汁源果粒橙" },
            { "NingMeng", "黄柠檬汁" },
            { "Qdi_caomei", "Q蒂草莓味" },
            { "Qdi_moka", "Q蒂摩卡巧克力味" },
            { "Qdi_zhenzi", "Q蒂榛子巧克力味" },
            { "QingDao", "青岛啤酒" },
            { "Qixi", "七喜" },
            { "ShaoXianCao", "摇8下烧仙草" },
            { "SuanMeiTang", "康师傅酸梅汤" },
            { "TaiPing_congxiang", "太平葱香味" },
            { "TaiPing_heihujiao", "太平黑胡椒和牛味梳打" },
            { "TaiPing_naiyan", "太平奶盐味梳打" },
            { "TaiPing_ouqin", "太平欧芹蒜蓉味梳打" },
            { "Tangdaren_haixian", "汤达人海鲜类口味" },
            { "Tangdaren_laniurou", "汤达人辣牛肉类口味" },
            { "Tangdaren_luosong", "汤达人罗宋汤面" },
            { "Tangdaren_rishi", "汤达人日式豚骨" },
            { "WaiXingRen", "外星人电解质水" },
            { "XianGuoCheng", "康师傅鲜果橙" },
            { "XueHua", "雪花啤酒" },
            { "Xuebi", "雪碧" },
            { "YeZiZhi", "100%椰子水" },
            { "haoliyou_caomei", "好丽友派草莓类口味" },
            { "haoliyou_mocha", "好丽友派抹茶类口味" },
            { "haoliyou_yuanwei", "好丽友原味派" },
        };

        public static string GetName(string skuKey) =>
            skuKey != null && Names.TryGetValue(skuKey, out var name) ? name : string.Empty;
    }
}
