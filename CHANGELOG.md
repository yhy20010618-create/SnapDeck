# 版本记录

## 3.3.18.0

- 修复自动长截图在较短选区、带固定顶栏的页面上刚开始就暂停的问题。先滚动一格，再根据实际移动距离调整速度。
- 页面短暂空白或显示上一屏时，先等待画面更新。点击继续会先检查当前位置，减少漏掉内容的风险。
- 持续无法拼接时，保留已截内容并暂停。可以稍向上滚动，让新旧画面有重叠，再点继续。

[下载此版本](https://github.com/yhy20010618-create/table-clip-img-releases/releases/tag/v3.3.18.0)

## 3.3.17.0

- 修复跨机文件回传过程中，修改时间变化或剪贴板短暂为空导致重复写回和鼠标旁连续提醒的问题。
- 后台核对可能重复的文件，避免慢速回传触发多余提示。同名、等长但内容变化的文件仍会正常交付。
- 增加跨机往返、分批到达、慢速校验和文件版本切换的隔离测试。

[下载此版本](https://github.com/yhy20010618-create/table-clip-img-releases/releases/tag/v3.3.17.0)

## 3.3.16.0

在线表格先等待富格式，减少重复补图及重复通知。[发行记录](https://github.com/yhy20010618-create/table-clip-img-releases/releases/tag/v3.3.16.0)

## 3.3.15.0

支持浅色、深色和跟随系统，更新工作台及应用图标。[发行记录](https://github.com/yhy20010618-create/table-clip-img-releases/releases/tag/v3.3.15.0)
