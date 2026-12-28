'==============================================================================
' Project : MechatronicsC3_C4 (Epson RC+ 7.0 / C3 & C4 6-Axis Robot)
' Purpose : 抓取紅/黑金屬圓柱工件 (開口朝上/朝下) 放入機丙第二題入料倉，
'           並透過 TCP/IP (#201, Port 6001) 通知 C# FX3UMonitor 數位孿生自動續動。
'
' 3D CAD Layout (World mm, Z-up):
'   - Robot Base (C4/C3) : (0, 0, 0)
'   - Station2 CAD Origin: (225, 450, 0) -> Feed Nest lands at (0, 378, 140)
'   - Supply Trays       : Red (-260, 260/160, 44), Black (+260, 260/160, 44)
'==============================================================================

Global String g_fx3u_ip$
Global Integer g_fx3u_port
Global Boolean g_fx3u_connected

'------------------------------------------------------------------------------
' 主程式：依序示範 4 種工件組合（紅上 -> 紅下 -> 黑上 -> 黑下）
'------------------------------------------------------------------------------
Function main
	Call InitRobot
	Call ConnectFX3UMonitor

	Print "=== MechatronicsC3_C4 啟動：4 種工件自動供料循環 ==="

	' 1. 紅色金屬 / 開口朝上
	Call PickAndFeedStation2("RED", "UP")
	Wait 0.5

	' 2. 紅色金屬 / 開口朝下（FX3UMonitor 將自動執行 180 度翻料）
	Call PickAndFeedStation2("RED", "DOWN")
	Wait 0.5

	' 3. 黑色金屬 / 開口朝上（FX3UMonitor RL 紅燈閃爍警示）
	Call PickAndFeedStation2("BLACK", "UP")
	Wait 0.5

	' 4. 黑色金屬 / 開口朝下（FX3UMonitor 180 度翻料 + RL 紅燈閃爍）
	Call PickAndFeedStation2("BLACK", "DOWN")

	Go P0
	Print "=== 4 種工件供料循環完成 ==="
	Call DisconnectFX3UMonitor
Fend

'------------------------------------------------------------------------------
' 單次測試入口（可於 Epson RC+ Run Window / Operator Window 直接選擇執行）
'------------------------------------------------------------------------------
Function main1
	' 紅料 / 開口朝上
	Call RunSingleFeed("RED", "UP")
Fend

Function main2
	' 紅料 / 開口朝下
	Call RunSingleFeed("RED", "DOWN")
Fend

Function main3
	' 黑料 / 開口朝上
	Call RunSingleFeed("BLACK", "UP")
Fend

Function main4
	' 黑料 / 開口朝下
	Call RunSingleFeed("BLACK", "DOWN")
Fend

Function RunSingleFeed(color$ As String, posture$ As String)
	Call InitRobot
	Call ConnectFX3UMonitor
	Call PickAndFeedStation2(color$, posture$)
	Go P0
	Call DisconnectFX3UMonitor
Fend

'------------------------------------------------------------------------------
' 機器人初始化
'------------------------------------------------------------------------------
Function InitRobot
	g_fx3u_ip$ = "127.0.0.1"
	g_fx3u_port = 6001
	g_fx3u_connected = False

	Motor On
	Power High
	Speed 60
	Accel 60, 60
	SpeedS 800
	AccelS 4000, 4000

	Call InitPoints
	Off 0 ' DO_GRIPPER = OFF (夾爪張開)
	Go P0 ' 回到安全待機點
Fend

'------------------------------------------------------------------------------
' 核心搬運動作：抓取指定顏色/姿勢工件 -> 放入機丙二入料倉 -> 通知 C# 數位孿生續動
'------------------------------------------------------------------------------
Function PickAndFeedStation2(color$ As String, posture$ As String)
	Integer pickPt

	' 依顏色與朝向選擇對應料盤點位
	If color$ = "RED" And posture$ = "UP" Then
		pickPt = 10 ' P10: P_PICK_RED_UP
	ElseIf color$ = "RED" And posture$ = "DOWN" Then
		pickPt = 11 ' P11: P_PICK_RED_DOWN
	ElseIf color$ = "BLACK" And posture$ = "UP" Then
		pickPt = 12 ' P12: P_PICK_BLACK_UP
	Else
		pickPt = 13 ' P13: P_PICK_BLACK_DOWN
	EndIf

	Print "準備抓取工件: ", color$, " / ", posture$, " (點位 P", Str$(pickPt), ")"

	' 1. 確認機丙第二題入料倉已就緒且空倉
	Call WaitStation2Ready

	' 2. 移動至料盤上方 -> 下降夾取 -> 抬升
	Off 0 ' 確保夾爪張開
	Go P(pickPt) +Z(80)
	Move P(pickPt)
	On 0 ' 夾爪閉合夾取金屬圓柱工件
	Wait 0.3
	Move P(pickPt) +Z(80)

	' 3. 移動至機丙第二題入料倉上方 (P20) -> 下降放入 (P21) -> 鬆爪退出
	Go P20
	Move P21
	Off 0 ' 釋放工件至機丙二入料倉
	Wait 0.3
	Move P20
	Go P0 ' 退回安全待機點，避免與機丙二滑台/旋臂干涉

	' 4. 通知 C# FX3UMonitor 入料倉已有工件（C# 將自動續動數位孿生循環）
	Call NotifyPartPlaced(color$, posture$)

	' 5. 等待機丙第二題完成辨識、翻料與排料循環
	Call WaitStation2Done
Fend

'------------------------------------------------------------------------------
' TCP/IP 通訊模組（連線至 C# FX3UMonitor EpsonRcBridgeServer :6001）
'------------------------------------------------------------------------------
Function ConnectFX3UMonitor
	String resp$

	OnErr GoTo ConnectErr
	SetNet #201, g_fx3u_ip$, g_fx3u_port, CRLF, NONE, 3, TCP
	OpenNet #201 As Client
	WaitNet #201, 3

	If TW = True Then
		Print "[WARN] 無法連線至 FX3UMonitor (", g_fx3u_ip$, ":", Str$(g_fx3u_port), ")，改以純模擬離線模式執行"
		g_fx3u_connected = False
		Exit Function
	EndIf

	g_fx3u_connected = True
	Print "[OK] 已連線至 FX3UMonitor TCP Bridge (#201)"
	resp$ = SendAndReceive$("HELLO,MechatronicsC3_C4")
	Print "[FX3U] ", resp$
	Exit Function

ConnectErr:
	Print "[WARN] TCP 連線例外 (Err=", Str$(Err), ")，改以純模擬離線模式執行"
	g_fx3u_connected = False
	EResume Next
Fend

Function DisconnectFX3UMonitor
	If g_fx3u_connected Then
		CloseNet #201
		g_fx3u_connected = False
	EndIf
Fend

Function SendAndReceive$(cmd$ As String) As String
	String line$
	Integer nBytes
	Integer retry

	If Not g_fx3u_connected Then
		SendAndReceive$ = "OFFLINE"
		Exit Function
	EndIf

	Print #201, cmd$
	line$ = ""
	For retry = 1 To 30
		nBytes = ChkNet(201)
		If nBytes > 0 Then
			Line Input #201, line$
			Exit For
		EndIf
		Wait 0.05
	Next retry

	SendAndReceive$ = line$
Fend

Function WaitStation2Ready
	String resp$
	Integer tries

	If Not g_fx3u_connected Then
		Exit Function
	EndIf

	For tries = 1 To 120
		resp$ = SendAndReceive$("QUERY_READY")
		If Left$(resp$, 7) = "READY,1" Then
			Print "[FX3U] 機丙二入料倉就緒，開始放料"
			Exit Function
		EndIf
		Wait 0.25
	Next tries
	Print "[WARN] 等待機丙二就緒逾時，繼續執行"
Fend

Function NotifyPartPlaced(color$ As String, posture$ As String)
	String cmd$
	String resp$

	cmd$ = "PLACE_PART," + color$ + "," + posture$
	If Not g_fx3u_connected Then
		Print "[SIM] 離線模式未送出: ", cmd$
		Exit Function
	EndIf

	resp$ = SendAndReceive$(cmd$)
	Print "[FX3U] 放料通知回覆: ", resp$
Fend

Function WaitStation2Done
	String resp$
	Integer tries

	If Not g_fx3u_connected Then
		Wait 2.0
		Exit Function
	EndIf

	Wait 0.6 ' 等待 C# 啟動循環
	For tries = 1 To 200
		resp$ = SendAndReceive$("QUERY_DONE")
		If Left$(resp$, 6) = "DONE,1" Then
			Print "[FX3U] 機丙二循環完成: ", resp$
			Exit Function
		EndIf
		Wait 0.25
	Next tries
	Print "[WARN] 等待機丙二循環完成逾時"
Fend

'------------------------------------------------------------------------------
' 初始化 C3/C4 六軸機器人點位 (世界座標 mm，避免直接改寫 .pts 導致 Checksum 錯誤 1122)
'------------------------------------------------------------------------------
Function InitPoints
	P0 = XY(0, 300, 340, 90, 0, 180)
	PLabel 0, "P_HOME"

	P10 = XY(-260, 260, 44, 90, 0, 180)
	PLabel 10, "P_PICK_RED_UP"

	P11 = XY(-260, 160, 44, 90, 0, 180)
	PLabel 11, "P_PICK_RED_DOWN"

	P12 = XY(260, 260, 44, 90, 0, 180)
	PLabel 12, "P_PICK_BLACK_UP"

	P13 = XY(260, 160, 44, 90, 0, 180)
	PLabel 13, "P_PICK_BLACK_DOWN"

	P20 = XY(0, 378, 260, 90, 0, 180)
	PLabel 20, "P_FEED_APPROACH"

	P21 = XY(0, 378, 152, 90, 0, 180)
	PLabel 21, "P_FEED_PLACE"

	SavePoints "robot1.pts"
	Print "[OK] 已寫入並儲存 7 組點位至 robot1.pts (P0, P10-P13, P20-P21)"
Fend
