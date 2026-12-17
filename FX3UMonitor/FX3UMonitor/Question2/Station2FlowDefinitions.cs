namespace FX3UMonitor.Question2;

public enum FlowMonitorMode
{
    None,
    HomeReturn,
    SingleCycle,
    ContinuousCycle,
    FlipOnly
}

public sealed record FlowStepDefinition(
    string StepId,
    int Order,
    string Title,
    string OutputY,
    string WaitSensorX);

/// <summary>
/// 機電整合丙級第二題 4 種模式（復歸、單一、連續、指定）完整動作步驟定義表。
/// </summary>
public static class Station2FlowCatalog
{
    public static readonly IReadOnlyList<FlowStepDefinition> HomeReturnSteps =
    [
        new("H1", 1, "啟動復歸黃燈閃爍", "Y17(GL)=OFF, Y15(RL)=OFF, Y16(YL) 0.5s 閃爍", "開始執行原點復歸（記錄計時）"),
        new("H2", 2, "停止馬達並讀取狀態", "Y6(R1)=OFF, Y7(R2)=OFF", "讀取目前 X0~X17、Y0~Y17 狀態"),
        new("H3", 3, "判斷夾爪夾持狀態", "（分支判斷）", "(Y3=ON 且 Y4=OFF) 或 X4(c0)=OFF → 夾持分支；否則打開分支"),
        new("H4A", 4, "[夾持中] 垂直缸上升至上端點", "Y1(A-)=OFF, Y0(A+)=ON → 到位後 Y0=OFF", "X0(a1)=ON"),
        new("H5A", 5, "[夾持中] 迴轉馬達一律正轉至 X6", "Y7(R2)=OFF, Y6(R1)=ON → 到位後 Y6=OFF", "X6(e1)=ON"),
        new("H6A", 6, "[夾持中] 垂直缸下降並打開夾爪", "Y1(A-)=ON→OFF；Y3=OFF, Y4(C-)=ON→OFF", "X1(a0)=ON → X4(c0)=ON"),
        new("H4B", 7, "[已打開] 迴轉缸回出料端", "Y2(B)=OFF", "X3(b0)=ON"),
        new("H5B", 8, "[已打開] 真空吸盤放料", "Y5(D+)=OFF, Y10(D-)=ON 300ms → Y10=OFF", "吹氣放料完成"),
        new("H7", 9, "確認黃燈閃爍滿 3 秒並回待機", "Y16(YL)=OFF, Y17(GL)=ON", "累計復歸時間 ≥ 3 秒")
    ];

    public static readonly IReadOnlyList<FlowStepDefinition> SingleCycleSteps =
    [
        new("S1", 1, "啟動運轉燈號", "Y17(GL)=OFF, Y15(RL)=ON", "進入等待進料"),
        new("S2", 2, "等待進料座放置圓料", "（無變更）", "X10(s0)=ON"),
        new("S3", 3, "判讀工件顏色與姿勢", "紅料 Y15 恆亮；黑料 Y15 0.5s 閃爍", "讀取 X11(s1) 姿勢、X12(s2) 顏色"),
        new("S4", 4, "[開口朝下] 氣壓夾爪夾料", "Y4(C-)=OFF, Y3(C+)=ON", "X4(c0)=OFF ＋ 延遲 500ms"),
        new("S5", 5, "[開口朝下] 垂直缸上升至上端點", "Y1(A-)=OFF, Y0(A+)=ON → 到位後 Y0=OFF", "X0(a1)=ON"),
        new("S6", 6, "[開口朝下] 依 X6/X7 雙向翻面", "X6=ON→Y7=ON；X7=ON→Y6=ON（到位後 OFF）", "X7(e0)=ON 或 X6(e1)=ON"),
        new("S7", 7, "[開口朝下] 垂直缸下降並張開夾爪", "Y1(A-)=ON→OFF；Y3=OFF, Y4(C-)=ON→OFF", "X1(a0)=ON → X4(c0)=ON"),
        new("S8", 8, "迴轉缸至進料端並真空吸取", "Y2(B)=ON；Y10=OFF, Y5(D+)=ON", "X2(b1)=ON → X5(ps1)=ON"),
        new("S9", 9, "迴轉缸回出料座並吹氣排料", "Y2(B)=OFF；Y5=OFF, Y10(D-)=ON 300ms→OFF", "X3(b0)=ON"),
        new("S10", 10, "計數累加並結束回待機", "Y15(RL)=OFF, Y17(GL)=ON", "紅/黑計數 +1、總計數 +1")
    ];

    public static readonly IReadOnlyList<FlowStepDefinition> ContinuousCycleSteps =
    [
        new("C1", 1, "啟動連續運轉燈號", "Y17(GL)=OFF, Y15(RL)=ON", "進入連續偵測進料"),
        new("C2", 2, "等待進料（10 秒無料終止；防夾手延遲 2 秒）", "Y15(RL)=ON", "10 秒內 X10(s0)=ON → 安全延遲 2 秒後再動作"),
        new("C3", 3, "判讀工件顏色與姿勢", "紅料 Y15 恆亮；黑料 Y15 0.5s 閃爍", "讀取 X11(s1) 姿勢、X12(s2) 顏色"),
        new("C4", 4, "[開口朝下] 氣壓夾爪夾料", "Y4(C-)=OFF, Y3(C+)=ON", "X4(c0)=OFF ＋ 延遲 500ms"),
        new("C5", 5, "[開口朝下] 垂直缸上升至上端點", "Y1(A-)=OFF, Y0(A+)=ON → 到位後 Y0=OFF", "X0(a1)=ON"),
        new("C6", 6, "[開口朝下] 依 X6/X7 雙向翻面", "X6=ON→Y7=ON；X7=ON→Y6=ON（到位後 OFF）", "X7(e0)=ON 或 X6(e1)=ON"),
        new("C7", 7, "[開口朝下] 垂直缸下降並張開夾爪", "Y1(A-)=ON→OFF；Y3=OFF, Y4(C-)=ON→OFF", "X1(a0)=ON → X4(c0)=ON"),
        new("C8", 8, "迴轉缸至進料端並真空吸取", "Y2(B)=ON；Y10=OFF, Y5(D+)=ON", "X2(b1)=ON → X5(ps1)=ON"),
        new("C9", 9, "迴轉缸回出料座並吹氣排料", "Y2(B)=OFF；Y5=OFF, Y10(D-)=ON 300ms→OFF", "X3(b0)=ON"),
        new("C10", 10, "計數累加，進料延遲 3 秒待下一件", "停止閃爍，Y15(RL)=ON", "延遲 3 秒後回到步驟 2"),
        new("C11", 11, "10 秒無料自動終止回待機", "Y15(RL)=OFF, Y17(GL)=ON", "連續循環結束")
    ];

    public static readonly IReadOnlyList<FlowStepDefinition> FlipOnlySteps =
    [
        new("F1", 1, "啟動翻料運轉紅燈閃爍", "Y17(GL)=OFF, Y15(RL) 0.5s 閃爍", "進入指定翻料流程"),
        new("F2", 2, "氣壓夾爪夾料", "Y4(C-)=OFF, Y3(C+)=ON", "X4(c0)=OFF ＋ 延遲 500ms"),
        new("F3", 3, "垂直缸上升至上端點", "Y1(A-)=OFF, Y0(A+)=ON → 到位後 Y0=OFF", "X0(a1)=ON"),
        new("F4", 4, "依 X6/X7 雙向翻面 180°", "X6=ON→Y7=ON；X7=ON→Y6=ON（到位後 OFF）", "X7(e0)=ON 或 X6(e1)=ON"),
        new("F5", 5, "垂直缸下降並張開夾爪", "Y1(A-)=ON→OFF；Y3=OFF, Y4(C-)=ON→OFF", "X1(a0)=ON → X4(c0)=ON"),
        new("F6", 6, "翻料完成回待機", "Y15(RL)=OFF, Y17(GL)=ON", "回復待機狀態")
    ];

    public static IReadOnlyList<FlowStepDefinition> GetSteps(FlowMonitorMode mode) => mode switch
    {
        FlowMonitorMode.HomeReturn => HomeReturnSteps,
        FlowMonitorMode.SingleCycle => SingleCycleSteps,
        FlowMonitorMode.ContinuousCycle => ContinuousCycleSteps,
        FlowMonitorMode.FlipOnly => FlipOnlySteps,
        _ => []
    };
}
