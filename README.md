# MotorWorkbench v2.1.0

Windows x64 单轴电机测功台架。运行 MotorWorkbench.exe，在试验库选择离线演练。现场接线、保护与样品额定值由工程师核对。

- 试验库支持双向刚度、扫点和十圈背隙。背隙及外部分析需要本机 Python 3.9+。只安装可信脚本包。
- 操作见使用说明.md。开发从源码目录 docs/platform.md 和三份版本文档开始。
- 在仓库或完整发布包中，源码目录为 Source。构建和验收见 BUILD.txt。本机自动化见源码目录 Automation/README.md。
- v2.0.0 移除了经典界面及其旧设备入口。旧 XML、USB-CAN、G474 和旧热试验流程请使用 v1.2.0 归档，切换程序前停止试验并确认现场状态。
