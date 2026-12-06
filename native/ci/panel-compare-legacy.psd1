# Old Windows scene ids → the number of the Mac PanelSnapshotTests scene
# that shows the same situation, so panel-compare.ps1 can already put them
# side by side. Only clear one-to-one states are listed.
#
# The Windows scenes are being renamed to the Mac numbers (「NN」 or
# 「NN-…」, #145 W2–W4). A renamed scene pairs by its own id, so its line
# here simply stops matching; nobody has to edit this file on the way.
# Delete it once no old id is left.
@{
    # 订阅配额 (quota job)
    '131a'                        = '01'  # 平时（4 个订阅）
    '131b'                        = '02'  # 点了 Codex
    '132a'                        = '03'  # 2 个订阅
    '132d'                        = '04'  # 8 个订阅
    '132e'                        = '05'  # 用完了、要登录、读不到、不走订阅
    '132f'                        = '06'  # 还没有订阅
    'state-paused-empty-overview' = '34'  # 网络暂停且无数字
    'state-policy-overview'       = '35'  # 组织策略关闭读取且无数字
    'state-paused-kept-overview'  = '36'  # 网络暂停并保留缓存
    'state-policy-kept-detail'    = '37'  # 组织策略关闭读取并保留桌面端记录
    '132q'                        = '38'  # 读取超时后显示缓存
    'state-readfailed-overview'   = '44'  # 读取超时且无数字
    'state-loading-overview'      = '46'  # 首次读取额度中

    # 近期消耗 (usage job)
    '134l'                        = '14'  # 曲线是 Token
    '134m'                        = '15'  # 曲线是活跃
    '134n'                        = '17'  # 费用换成人民币
    '134p'                        = '18'  # 指着曲线画的那个数字
    '134b'                        = '19'  # 指着曲线
    '134-active-row'              = '20'  # 指着活跃
    '134r'                        = '21'  # 换周期，旧的变淡
    '134q'                        = '22'  # 第一次打开，还没读出来
    '134s'                        = '23'  # 这段时间没有用量
    '134-unavailable'             = '24'  # 读取失败
    '134o'                        = '53'  # Token 换成万、亿
    '134-peak-left'               = '59'  # 峰值标签贴左边

    # 展开详情 (usage job)
    '135a'                        = '11'  # 点开详情
    '135c'                        = '12'  # 详情切到费用
    '135d'                        = '13'  # 模型分布点开其余 3 个
    '135-cost-large'              = '25'  # 花了 71711 美元

    # 登录和顶栏 (ui job, actions-smoke.ps1)
    '136j'                        = '26'  # 没登录
    '136k-asking'                 = '27'  # 登录：等浏览器确认
    '136l'                        = '28'  # 登录没成功
    '136b'                        = '29'  # 顶栏：发现更新
}
