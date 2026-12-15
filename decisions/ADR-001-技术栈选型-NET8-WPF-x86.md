# ADR-001 技术栈选型：.NET 8 + WPF（x86）

- 状态：accepted
- 日期：2026-12（回溯记录；决策发生在项目启动期）

## 背景

部署目标为车间 Windows 工控机。早期因部署机系统较老，曾考虑 .NET Framework 4.8 + WinForm + DevExpress（技术方案早期演算稿）。

## 决策

采用 **.NET 8 + WPF**（`net8.0-windows10.0.19041`），UI 采用 **HandyControl + LiveCharts2**，`PlatformTarget=x86`。

## 理由

1. **x86 是硬约束**：随包复制的 `libusbK.dll` 为 32 位原生依赖；公司 UDL 安装包部署的 `UDL2_Server.dll`（固定目录 `C:\Public-T\Software\UDL`，每台工控机均有）亦为 32 位 COM——进程位数必须匹配。
2. WPF + MVVM（CommunityToolkit.Mvvm）满足 SCADA 风格暗色 UI 与 7×24 长时运行的稳定性诉求。
3. 部署环境可承载 .NET 8（早期"老系统"顾虑已解除）。

## 影响

- 日志采用 Serilog；告警邮件采用 HTTP 邮件 API（HttpClient / IHttpClientFactory），未用 MailKit / log4net。
- 其他文档（如需求 Spec 中的早期选型建议）与本决策不一致时，以本 ADR 为准。
