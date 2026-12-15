# AGENTS.md

This file provides guidance to Codex (Codex.ai/code) when working with code in this repository.

## 개요

SQL Server Workspace — SSMS 대체용 WPF 데스크톱 도구. Object Explorer 트리, Monaco 기반 SQL 에디터 탭, 테이블 데이터 직접 편집, 저장 프로시저 참조 분석을 제공한다.

- `SqlServerWorkspace/` — 실제 애플리케이션 (`net10.0-windows7.0`, WPF, nullable/ImplicitUsings 활성화)
- `SqlServerWorkspace.Tests/` — xUnit 테스트 (단위 / SQL Server 통합 / WPF UI·WebView2 종단 테스트)
- `TreeViewTest/` — TreeView 들여쓰기 실험용 스크래치 프로젝트 (`net9.0-windows7.0`). 본 앱과 코드를 공유하지 않으며, 기능 작업 시 건드릴 필요 없음

## 명령어

```powershell
dotnet build SqlServerWorkspace.sln            # 전체 빌드
dotnet build SqlServerWorkspace/SqlServerWorkspace.csproj
dotnet run --project SqlServerWorkspace        # 실행
dotnet test SqlServerWorkspace.Tests           # 테스트 (SQL 통합 테스트는 건너뜀)
```

**SQL Server 통합 테스트**: 환경 변수 `SSW_TEST_SQL`에 master 접속 문자열을 주면 실제 서버로 돈다. 테스트가 임시 DB(`ssw_t_*`)를 만들고 지우므로 **운영 서버를 가리키지 말 것**. Docker로 띄우는 예:

```powershell
docker run -d --name ssw-test-sql -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD=<비밀번호> -p 14333:1433 mcr.microsoft.com/mssql/server:2022-latest
$env:SSW_TEST_SQL = "Server=localhost,14333;User Id=sa;Password=<비밀번호>;TrustServerCertificate=True"
dotnet test SqlServerWorkspace.Tests --blame-hang-timeout 4m
```

- 에디터 탭 테스트는 WebView2 런타임이 필요하다(Monaco는 앱에 포함되어 인터넷이 필요 없다).
- 대용량 DB 성능 측정(`Tests/Perf/LargeDatabaseBenchmark.cs`)은 `SSW_TEST_SQL`과 `SSW_PERF_DB`(측정할 DB 이름)가 둘 다 있을 때만 돈다. 화면 측정은 레이아웃 시간만 잰다(원격 데스크톱에서는 프레임 대기가 섞인다). 화면 PNG는 `SSW_SNAPSHOT_DIR`(+ `SSW_TEST_SQL`)을 주면 `SnapshotTests`가 남긴다(WebView2 영역은 비어 보인다).
- 개체 이름 캐시는 `Cache.Loader`를 바꿔 끼우면 DB 없이 시험할 수 있다(끝나면 `Cache.DefaultLoader`로 되돌린다).
- 테스트는 모듈 초기화에서 `SSW_DATA_DIR`을 임시 폴더로 바꾸므로 실제 `connection.json`/WebView2 폴더를 건드리지 않는다.
- UI 테스트는 프로세스당 하나인 `App`을 STA 스레드(`Tests/Infrastructure/WpfApp.cs`)에 띄워 공유한다. 병렬 실행은 꺼져 있다(정적 전역 상태).
- 대화상자는 `UserPrompt.AskName` / `UserPrompt.Confirm` / `UserPrompt.Alert`를 바꿔 끼워 대신 답한다. 앱 코드에서 확인/알림 창은 `MessageBox` 대신 이것을 쓴다(테스트가 멈추지 않게).

**앱을 실제 연결 없이 시험 실행**: `SSW_DATA_DIR` 환경 변수를 주면 그 폴더의 `connection.json`/`settings.json`/`crash.log`와 WebView2 폴더를 쓴다.

**빌드 부작용**: `SqlServerWorkspace.csproj`의 `AutoIncrementBuildNumber` 타겟이 빌드마다 `SqlServerWorkspace/build.counter`를 증가시켜 파일을 덮어쓴다(버전이 `1.0.0.{counter}`가 됨). 테스트 빌드도 앱을 빌드하므로 같이 올라간다. `*.counter`는 gitignore 대상이다.

## 아키텍처

### 전역 상태와 정적 매니저

MVVM이 아니다. code-behind + `static` 매니저 클래스 조합이고, 대부분의 매니저는 확장 메서드 모음으로 되어 있다.

- `ResourceManager` — 앱 전역 상태의 진원지. `Connections`(`List<SqlManager>`), `RootNodes`(트리 루트), `Settings`, 아이콘 SVG path/색상 상수. `Init()`이 `MainWindow` 생성자에서 `connection.json` / `settings.json`을 로드한다. 연결 추가/수정/삭제는 `AddConnection` / `UpdateConnection` / `RemoveConnection`.
- `TreeViewManager` — 노드 생성(`CreateServerNode` / `CreateDatabaseNode` / `CreateObjectNode`)과 지연 로딩(`LoadChildrenAsync` / `ExpandAsync` / `ToggleAsync` / `RefreshAsync`)
- `TreeViewContextMenu` — 노드 종류별 메뉴(`GetMenuItems`), 단축키 매핑(`GetShortcutFunction`), 이름변경/복제/삭제/새로 만들기/연결 관리 처리
- `TabManager` — `LayoutDocumentPane` 확장 메서드. 탭 열기(`OpenTabAsync` / `OpenObjectTabAsync` / `OpenQueryTabAsync`), 에디터 단축키(Ctrl+S/F5/F6)
- `WebViewManager` — WebView2 ↔ Monaco JS 브릿지
- `ResultPanelManager` — 하단 결과/메시지 탭
- `SPReferenceAnalyzer` — 프로시저 본문 참조 분석(순수 함수)
- `Common` — 로그 패널에 쓰는 정적 로거(`Common.Log`, 어느 스레드에서 불러도 됨), 클립보드(`Common.SetClipboardText`), 상태 표시줄 작업 표시(`using var activity = Common.BeginActivity("usp_x 실행", isCancellable)` — 진행 중에는 "… 중… 3.2초", 끝나면 "… · 3.4초". UI 스레드가 아니면 아무것도 하지 않는다)

### TreeNode 경로 규약

`TreeNode.Path`는 노드의 고유 식별자이자 연결 해석 키다: `{connectionId}/{database}/{Table|View|Function|Procedure}/{objectName}`. 프로시저 아래 참조 노드는 프로시저 경로 아래로 이어진다. **경로는 반드시 `TreePath`로 만들고 읽는다** — 각 구간을 이스케이프(`%`→`%25`, `/`→`%2F`)하므로 이름에 `/`가 있어도 구간이 어긋나지 않는다. 문자열을 직접 이어 붙이지 말 것.

- 인증 방식과 관계없이 항상 **서버 노드 → DB 노드 → 타이틀 4개 → 개체** 구조다. 연결 설정의 `Database`가 비어 있으면 서버의 DB 목록을 백그라운드로 읽고, 쉼표로 여러 개를 적으면 그 DB만 보여준다.
- `connectionId`는 `{server}_{랜덤4자}`로 실행 때마다 새로 만든다(저장하지 않음). 서버 노드에 보이는 이름은 `SqlManager.DisplayName`(`server (user)`).
- `ResourceManager.GetSqlManager(node)`는 첫 구간으로 연결을 찾는다(원본, DB 미지정). DB 작업에는 `GetDatabaseManager(node)` 또는 `connection.ForDatabase(db)`를 쓴다.
- `ResourceManager.FindNode(path)`로 노드를 찾는다. 시각 트리(컨테이너)로 노드를 찾지 말 것 — 가상화 때문에 화면 밖 항목은 컨테이너가 없다.

### 트리 지연 로딩과 노드 상태

- `TreeNode.IsLazy`(서버/DB/타이틀/프로시저) 노드는 펼칠 때 `TreeViewManager.LoadChildrenAsync`가 자식을 채운다. 조회는 `Task.Run`, 노드 갱신은 호출한 UI 스레드에서 한다. 같은 노드를 동시에 읽으면 같은 Task를 공유한다.
- `IsLoaded`(읽었는지), `IsLoading`(진행 표시), `CanExpand`(화살표 표시 = 자식 있음 || 아직 안 읽은 지연 노드), `IsSelected`/`IsExpanded`(TreeViewItem과 TwoWay), `IsVisible`(키워드 필터 결과), `Badge`(이름 옆 흐린 보조 표시, 목록 노드의 개체 수)
- **키워드 필터는 `TreeViewItem.Visibility`로 숨기지 말 것.** `MainWindow.Refresh`가 `IsVisible`을 계산한 뒤 각 자식 목록의 컬렉션 뷰(`CollectionViewSource.GetDefaultView(children).Filter`)로 숨긴 노드를 목록에서 뺀다. 높이 0으로 숨기면 가상화 패널이 화면을 채우려고 숨긴 항목의 컨테이너를 전부 만들어, 프로시저 4만 개에서 필터 한 번에 수십 초 멈췄다. 목록을 새로 읽으면(`LoadChildrenAsync` 끝) `RefreshMainWindow`가 새 컬렉션에도 필터를 건다.
- 아이콘은 `TreeNode.IconGeometry`/`IconBrush`(문자열마다 한 번 만들어 얼린 객체를 공유하는 `IconCache`)에 바인딩한다. `Path.Data`에 문자열을 바인딩하면 컨테이너가 재사용될 때마다 경로를 다시 해석한다.
- 다시 읽을 때는 `MergeChildren`이 (종류, 이름)이 같은 기존 노드를 유지한다 → 펼침/선택/참조 상태가 남는다. 자식은 컬렉션을 통째로 바꿔 한 번에 갱신한다.
- 클릭/Enter: 개체는 탭을 열고, 골격 노드는 토글한다(`MainWindow.ActivateNodeAsync`). 더블클릭의 두 번째 클릭은 무시한다. 화살표/→/+/* 로 펼칠 때도 `Expanded` 이벤트에서 지연 로딩한다.
- 코드로 노드를 선택할 때는 `MainWindow.SelectNode(node)`(조상 펼침 + 가상화된 항목 생성 + 선택)를 쓴다.

### SqlManager: 설정과 접속 DB를 분리

- `Database` = **연결 설정**(저장됨, 쉼표 구분 목록 또는 빈 값). `CurrentDatabase` = **실제 접속 DB**(저장 안 함).
- 하나의 `SqlManager`를 공유하며 `Database`를 바꿔 쓰던 예전 방식은 다른 DB를 클릭하면 열린 탭의 저장/실행이 엉뚱한 DB로 나가고, 설정까지 덮어썼다. **DB 작업은 항상 `ForDatabase(db)` 사본**으로 하고 공유 인스턴스를 바꾸지 말 것. 탭(`EditorTabContext.Manager`, `TableViewControl.Manager`)은 연 DB로 고정된 사본을 갖는다.
- 접속 문자열은 `SqlConnectionStringBuilder`로 만든다. 비밀번호는 `connection.json`에 DPAPI(현재 사용자)로 암호화해 저장한다(`StoredPassword`/`PasswordProtector`). 예전 평문 파일은 읽은 뒤 암호화해 다시 저장한다. 다른 PC/계정에서 만든 비밀번호는 풀지 못해도 **원래 저장 값을 그대로 다시 저장**한다(`IsPasswordUnreadable`, 새 비밀번호를 넣을 때까지). Edit Connection으로 다시 입력.
- Edit Connection(`ResourceManager.UpdateConnection`): 서버/인증/계정이 바뀌면 **새 Id**를 준다(열린 탭은 `ConnectionView`가 확인을 받고 닫는다). DB 목록/비밀번호만 바뀌면 Id를 유지하고, 비밀번호는 열린 탭의 연결 사본에도 반영한다(`GetConnectionTabManagers`).

### 개체 이름 표시 규약 (SqlObjectName)

트리/탭/캐시의 개체 이름은 "표시 이름"이다: dbo는 이름만(`usp_x`), 다른 스키마는 `schema.name`(`sales.usp_x`), 이름에 `.`/대괄호 등이 있으면 `[a.b]`처럼 감싼다. SQL을 만들 때는 `SqlObjectName.FromDisplayName(표시이름).Quoted`(`[schema].[name]`)를 쓴다. 사용자가 입력한 이름은 `SqlObjectName.Parse`(스키마 생략 시 서버 기본 스키마 규칙). 이름을 SQL 문자열에 그대로 넣지 말 것(값은 파라미터, 이름은 `Quote`).

### 에러 처리 규약 (SqlManager)

호출 전에 대상 메서드를 확인할 것:

- `Execute`, `ExecuteScript`, `MakeTable`, `Rename*`, `*Column`, `CopyObject`, `RenameObject`, `RemoveObject`, `SetDescription`, `SetPrimaryKey` 등 → **성공 시 빈 문자열, 실패 시 에러 메시지 문자열**(예외를 던지지 않음)
- `Select`, `Scalar`, `GetTableInfo`, `GetObject` 등 조회 계열 → **예외를 그대로 던진다**. `GetTableInfo`는 테이블이 없으면 `Exists == false`인 빈 정보를 돌려준다.
- `ExecuteMultipleQueries` → `MultipleQueryResult`에 결과셋/메시지/오류/영향 행 수를 담는다. GO로 나뉜 배치를 한 연결에서 실행하고 실패한 배치에서 멈춘다(`[배치 n/m]`).
- **사용자 SQL**(F5, Ctrl+S, 테이블 탭 조회)은 `ExecuteMultipleQueries` / `ExecuteScript`로만 실행한다: 시간 제한 없음(`CreateUserCommand`, CommandTimeout 0), `CancellationToken`으로 취소(`IsCancelled`, `CancelledMessage`), 끝났을 때 열린 트랜잭션은 롤백하고 알린다(`RolledBackTransactionCount`, `TransactionWarning`). 롤백 명령에도 시간 제한이 없고, 롤백에 실패하면 그 연결 풀을 비워(서버가 롤백) `-1`로 알린다. 실행마다 풀의 연결을 새로 쓰므로 BEGIN TRAN은 한 번의 실행 안에서 COMMIT까지 해야 한다.
- `SetPrimaryKey`는 참조 외래키 삭제 → PK 삭제 → PK 생성을 한 트랜잭션으로 한다(실패하면 아무것도 바뀌지 않음). 지우는 외래키는 **기본키를 참조하는 것만**이다(UNIQUE 키를 참조하는 외래키는 남는다).
- `ReadTable`은 이름이 없거나 겹친 결과 컬럼에 이름을 지어 붙이고(`Column2`, `id_2`) 표시를 남긴다(`SqlManager.IsGeneratedColumnName`). 지은 이름은 실제 컬럼과 같아도 테이블 컬럼으로 보지 않는다(그리드 읽기 전용, `SaveTableChanges` 거절). `GetTableInfo`는 사용자 테이블만 찾는다(뷰/함수는 `Exists == false`).
- `SaveTableChanges(tableInfo, dataTable)` → `TableSaveResult`. 행 상태(RowState)로 추가/수정/삭제를 구분하고 원래 키 값으로 행을 찾는다. 한 트랜잭션이며, Identity/계산/rowversion/UDT 컬럼은 쓰지 않는다. 기본키가 없거나 결과에 테이블에 없는 컬럼(조인/별칭)이 있으면 거절한다.

프로시저/함수/뷰의 **복제**는 정의문 머리만 바꿔(`SqlScript.ReplaceObjectName`) 항상 `CREATE`로 새로 만든다(같은 이름이 있으면 실패). **이름 변경**은 `sp_rename` 뒤 정의문 머리를 새 이름으로 맞춰 `ALTER`한다(한 트랜잭션, 개체가 그대로라 권한/확장 속성/뷰 인덱스/INSTEAD OF 트리거가 남는다). 인덱스가 있는 뷰(ALTER VIEW가 인덱스를 지움), 암호화된 개체, 다시 컴파일되지 않는 본문은 머리 고치기를 건너뛴다(편집기가 열 때 고쳐 보여줌). 머리 고치기 실패가 트랜잭션 전체를 끝내면(XACT_ABORT 등) 이름만 다시 바꾼다. 정의를 다시 실행할 때는 만들 때의 ANSI_NULLS/QUOTED_IDENTIFIER를 따른다(`GetModuleDefinition`).

### 레이아웃 (AvalonDock)

`MainWindow.xaml`의 `MainDockingManager` 구조:

- `DatabasePane` → Object Explorer (`DatabaseTreeView`, `Views/CustomControls/LazyTreeView`). 가상화(Recycling)를 쓰며, TreeViewItem 템플릿은 기본 템플릿과 같은 골격(`PART_Header` + `ItemsHost`)이어야 가상화가 제대로 잰다. `LazyTreeView`는 읽기 전 지연 노드를 UI 자동화에 "펼칠 수 있음"으로 알린다(기본 TreeViewItem은 자식이 없으면 잎으로 보고).
- `EntryDocumentPane` (`LayoutDocumentPane`) → 열린 탭. **탭 식별은 `ContentId`(= `TabManager.GetTabKey`: 연결/DB/종류/이름)**. 제목은 표시용이며 같은 이름이 있으면 `(db)`를 붙인다. New Query는 누를 때마다 새 탭.
- `StatusPanel` (`LayoutAnchorablePane`) → 하단 패널. `ContentId`로 구분: `"LOG"`, 결과셋 `"RESULT_0"`…, 메시지 `"MSG"`. 실행할 때마다 이전 결과 탭을 지우고 새로 만든다(`ResultPanelManager.ShowResults`, 숨김/띄움/자동 숨김 상태의 옛 결과 탭도 지운다).
- **AvalonDock은 비어 있는 창을 레이아웃에서 떼어 낸다**(탭을 끌어 창을 나누고 원래 창을 비우거나, 로그 패널을 다른 곳으로 옮길 때). 떼어 낸 창에 넣은 탭/결과는 보이지 않으므로, 탭을 열 때는 `MainWindow.DocumentPane`, 결과를 넣을 때는 `MainWindow.ResultPane`(필요하면 아래 창을 다시 붙임)을 쓴다. 탭 찾기는 `TabManager.GetAllDocuments`(레이아웃 전체, 띄운 창 포함)로 한다 — `EntryDocumentPane.Children`만 보면 옮긴 탭을 놓친다.

노드 타입에 따라 탭 내용이 갈린다: `TableNode` → `TableViewControl`(그리드 편집기), `Database`(쿼리)/`View`/`Function`/`ProcedureNode` → Monaco `WebView2`(`Tag`에 `EditorTabContext`). 문서를 닫으면 `MainWindow`가 WebView2를 Dispose하고 `EditorTabContext.MarkClosed()`로 진행 중 초기화를 끝낸다.

### Monaco 에디터 브릿지

**Monaco(0.30.1)는 앱에 포함되어 있다**(`Resources/monaco/vs/...`, 출력 폴더로 복사됨, MIT). WebView2가 `Resources` 폴더를 가상 호스트(`SetVirtualHostNameToFolderMapping`, `https://editor.ssw.example/` — `.example`은 실제로 쓰이지 않는 예약 도메인)로 열고 `monaco.html`로 이동한다. 예전에는 cdnjs에서 받아 탭을 열 때마다 인터넷을 기다렸고 막힌 망에서는 에디터가 뜨지 않았다. Monaco를 바꿀 때는 npm 패키지 `min/vs`에서 필요한 파일만(loader, editor.main.*, base/worker, codicon.ttf, basic-languages/sql) 옮긴다. WebView2 사용자 데이터는 `%LOCALAPPDATA%\SqlServerWorkspace\WebView2`(첫 인스턴스는 `default`, 이후 `instance-{pid}`)에 저장된다.

- C# ↔ JS는 `WebViewManager`가 `ExecuteScriptAsync`로 전역 함수를 호출한다: `setEditorText` / `getEditorText` / `getSelectedText` / `setAutocompleteData` / `findCompletions`. **텍스트는 `ToJavaScriptString`(JSON, 기본 인코더 = 순수 ASCII)으로 넘긴다** — 역슬래시/U+2028이 그대로 들어가면 본문이 깨지거나 스크립트 응답이 멈춘다.
- **자동완성**: C#은 종류별 이름 배열만 JSON 객체 리터럴로 넘긴다(`{t, v, f, p}`, `BuildAutocompletePayload`). 제안은 JS(`findCompletions`)가 입력 중인 낱말로 걸러 최대 200개만 만든다(앞부분 일치 먼저, `schema.` 뒤에서는 그 스키마만, `incomplete: true`로 낱말이 길어질 때마다 다시 묻는다). 예전처럼 이름마다 제안 객체를 만들어 통째로 넘기면 개체 수만 개에서 수 MB가 되고 키마다 에디터가 버벅였다.
- 페이지 이동 완료 뒤에도 Monaco 로딩이 끝나야 함수가 생긴다. `monaco.html`이 `window.editorReady = true`를 세우고 C#은 그것을 기다린다(`WaitForEditorReadyAsync`). 모든 스크립트 호출에는 시간 제한(`ScriptTimeout`)이 있다.
- SmartScreen 평판 확인은 끈다(`IsReputationCheckingRequired = false`). 가상 호스트도 https 주소라 켜 두면 이동할 때마다 인터넷으로 평판을 물어 탭 초기화가 가끔 2초 넘게 걸렸다.
- 브라우저 단축키(Ctrl+R 새로고침 등)는 끈다(`AreBrowserAcceleratorKeysEnabled = false`). Monaco 옵션 `unusualLineTerminators: 'off'`(기본값 prompt는 confirm 창으로 스크립트 실행을 막는다).
- JS 쪽 함수 시그니처를 바꾸면 `monaco.html`과 `WebViewManager` 양쪽을 함께 고쳐야 한다.

DB에서 읽은 정의문은 `SqlScript.BuildEditorScript`로 에디터에 넣는다: 머리의 `CREATE`만 `ALTER`로 바꾸고(PROC/PROCEDURE/FUNCTION/VIEW/TRIGGER, 주석/문자열은 건드리지 않음), 머리 이름이 실제 이름과 다르거나(sp_rename/SSMS 이름 바꾸기의 흔적) 스키마가 없으면 실제 이름(스키마 포함)으로 고치며 — 스키마 없는 ALTER는 서버가 접속 사용자의 기본 스키마부터 찾아 다른 개체를 바꿀 수 있다 — ANSI_NULLS/QUOTED_IDENTIFIER가 꺼진 채 만든 개체는 `SET ... OFF` + `GO`를 앞에 붙인다.

Ctrl+S는 **뷰/함수/프로시저 탭에서만** 동작한다(`SqlScript.PrepareObjectSaveScript` → `SqlManager.ExecuteBatches`). 정의 머리가 하나 이상 있고 모두 그 탭의 개체여야 하며, 실행하는 배치는 정의·`SET ANSI_NULLS/QUOTED_IDENTIFIER`·확장 속성 프로시저뿐이다. 그 밖의 배치(GO 뒤의 테스트용 EXEC, DROP 등)는 건너뛰고 로그로 알린다. 스키마 없는 머리에는 탭의 스키마를 붙인다. 쿼리 탭의 Ctrl+S는 아무것도 실행하지 않는다. 실행 중 표시(`EditorTabContext.TryBeginRun`)는 await 전에 세워 연속 입력으로 두 번 실행되지 않게 한다.

### 저장 프로시저 참조 분석

`SPReferenceAnalyzer.Analyze(본문, ObjectNames, 자기이름)`가 주석을 지운 본문(`SqlScript.StripComments`)에서 식별자 집합을 만들어 객체 이름 목록과 대조한다. 파서가 아닌 휴리스틱이다(동적 SQL 문자열 속 이름도 참조로 본다, `@변수`/`#임시`는 제외, dbo가 아닌 개체는 스키마도 본문에 있어야 한다). 트리에서 프로시저를 펼치면 DB의 정의문으로, 에디터에서 F6을 누르면 저장 전 본문으로 분석해 `TreeViewManager.ApplyReferences`로 노드 아래에 붙인다.

분석은 `ObjectNames.Index`(이름 → 개체 색인, 처음 쓸 때 한 번 만듦)로 본문의 식별자를 바로 찾는다. 결과는 목록 순서(dbo 먼저, 이름순)다.

객체 이름 목록은 `Cache.GetObjectNames(db사본)`에 (연결, DB) 단위로 캐시한다(스레드 안전, 동시에 불러도 한 번만 조회).

- 없으면 `SqlManager.SelectAllObjectNames`(sys.objects 한 번 조회 → 종류별로 나눔)로 읽는다. 트리 목록(`Select*Names`)도 INFORMATION_SCHEMA가 아닌 sys.objects를 읽는다(종류: `U` / `V` / `FN,IF,TF,FS,FT` / `P,PC,RF,X`).
- 타이틀 노드를 읽으면 캐시의 **그 종류만** 바꾸고(`Cache.Update`) 나머지 이름과 색인을 백그라운드로 미리 읽는다(`Cache.Prefetch`). DB 노드 새로고침/연결 수정은 버린다(`Invalidate*`).
- 캐시 값은 읽기 시작할 때의 세대와 함께 둔다. 읽는 도중에 `Invalidate`/`Update`가 오면 그 결과는 옛것으로 보고 쓰지 않는다(늦게 끝난 조회가 새로고침 전 목록을 다시 넣지 않게).

### 테이블 탭 (TableViewControl)

- 처음 열 때 `SELECT TOP (1000) * FROM [schema].[name]`(`TableQueryBuilder.DefaultRowLimit`). 전부 보려면 편집기에서 TOP을 지우고 Run.
- AvalonDock은 탭을 바꿀 때마다 `Loaded`를 다시 올리므로 초기화는 한 번만 한다.
- 조회는 `ExecuteMultipleQueries`(첫 결과셋을 그리드에). 결과가 없는 문장/오류는 로그만 남기고 그리드는 그대로 둔다.
- **저장할 수 있는 결과는 테이블 하나를 읽는 단순 SELECT뿐이다**(`SqlScript.FindEditableTable` + `TableViewControl.FindSaveTarget`): 선택 목록은 컬럼이나 `*` 하나만(식·값·다른 이름·같은 컬럼 두 번·`*`와 컬럼 섞기 불가), FROM은 테이블 하나(조인/APPLY/UNION/하위 쿼리/GROUP BY/HAVING/여러 문장 불가), DB 이름을 적었으면 이 탭의 DB여야 한다. 그 외 결과는 읽기 전용으로 보여 주고 `SaveUnavailableReason`에 이유를 남긴다. 예전에는 쿼리 어디서든 첫 FROM을 저장 대상으로 삼아 엉뚱한 테이블/DB의 행이 바뀌었다.
- Save는 편집 중인 셀을 먼저 확정하고, 커밋 직후 `AcceptChanges`한 뒤 다시 조회한다(다시 조회가 실패해도 같은 변경을 두 번 저장하지 않음).
- 그리드 바인딩은 `DataTableExtension.CreateColumnBinding` — 이름에 `.`/`]`/`,` 등이 있으면 WPF 속성 경로가 깨지므로 순서(`DataRowView[int]`)로 읽기 전용 바인딩한다.
- 결과/테이블 그리드 컬럼은 `SqlDataGridTextColumn`이다: 보기용 셀에서만 NULL을 흐린 기울임꼴 `NULL`, 바이너리를 `0x…`(앞 64바이트)로 보여 주고(편집할 때는 원래 바인딩, NULL은 빈 칸), 숫자는 오른쪽 정렬(`GridCellNumber`), 최대 너비 480. 행/컬럼 가상화(Recycling)를 켜 두었으므로 셀 하나를 만드는 비용을 늘리지 말 것(바인딩 설명은 컬럼마다 한 번만 만든다).

### 영속 데이터

실행 파일 디렉터리(`AppPaths.DataDirectory`, `SSW_DATA_DIR`로 바꿀 수 있음)에 저장된다:

- `connection.json` — 연결 목록. 비밀번호는 DPAPI로 암호화된 `dpapi:...` 값. `Id`/`CurrentDatabase`/`Nodes`는 저장하지 않는다. JSON이 깨져 있으면 `connection.json.broken-날짜시각`으로 보관한 뒤 빈 목록으로 시작하고, 파일을 읽지 못했으면(잠김/권한) 그 실행에서는 저장하지 않는다(`IsConnectionSaveBlocked`) — 원래 목록을 덮어쓰지 않기 위해서다.
- `settings.json` — 창 위치/상태, External Explorer 검색 설정. 3초 주기 `DispatcherTimer`와 창을 닫을 때 저장한다.

### 스타일

전역 리소스 딕셔너리 하나(`App.xaml`, 약 1200줄)에 다크 테마 색상, 암시적 스타일, 컨트롤 템플릿이 전부 들어 있다. 새 UI를 만들 때는 여기 정의된 키를 재사용한다.

- 색: `DarkBackground`(#1E1E1E, 본문) / `PanelBackground`(#252526, 도구 모음·상태 표시줄·미리 보기) / `ControlBackground` / `DarkBorder` / `HoverBackground` / `SelectedBackground`·`AccentSoftBackground`(선택) / `DarkForeground` / `MutedForeground`(보조 글자) / `NullForeground` / `SswColor`·`SswColor2`(보라 강조) / `RunningBackground`(실행 중 상태 표시줄) / `InfoColor`·`SuccessColor`·`WarningColor`·`ErrorColor`
- 스타일: 기본 `Button`(어두운 면), `PrimaryButton`(대화상자 주 동작, 보라 면), `PrimaryToolbarButton`/`HorizontalButton`(도구 모음), `DialogLabel`/`DialogHint`(대화상자 입력란 이름/도움말), `GridCellText`/`GridCellNumber`, `TreeViewText`/`TreeViewBadge`, `DarkDataGrid`/`DarkDataGridSimple`, `DarkListBox`
- 암시적 `ScrollViewer` 템플릿의 `ScrollContentPresenter`에는 반드시 `CanContentScroll="{TemplateBinding CanContentScroll}"`과 `Margin="{TemplateBinding Padding}"`이 있어야 한다. 앞의 것이 빠지면 트리/결과 그리드/리스트의 가상화가 통째로 꺼지고, 뒤의 것이 빠지면 `TextBox`의 Padding이 먹지 않는다(TextBox는 Padding을 안쪽 ScrollViewer로 넘긴다). 세로 스크롤바는 내용 위에 겹쳐 그려지므로 오른쪽 정렬 글자는 여백을 둔다.
- `BaseFont`는 `Proxima Nova, Segoe UI, Malgun Gothic`(크기 13). Proxima Nova는 상용 글꼴이라 앱에 넣지 않는다 — 설치된 PC에서만 쓰이고 없으면 Segoe UI, 한글은 맑은 고딕으로 그린다. Meiryo UI는 역슬래시를 ¥로 그리므로 쓰지 말 것. SQL을 보여 주는 곳(에디터, 테이블 편집 창 미리 보기)은 `Consolas`.
- 앱 전체 암시적 `TextBlock` 스타일은 `Height=20`, 가운데 정렬이다. 코드로 만든 TextBlock이나 높이가 다른 곳에서는 명시 스타일을 주거나 `Height = double.NaN`으로 덮어쓴다(안 그러면 글자가 위로 붙는다).
- `App.xaml`은 `ShutdownMode="OnMainWindowClose"`(External Explorer 같은 창이 남아도 메인 창을 닫으면 종료).
- 제목 표시줄은 `WindowTheme`(앱 시작 때 `Register`)가 모든 창에 어둡게 건다(DWM 속성). 창이 보인 뒤에 바꾸면 Windows 10이 바탕을 다시 그리지 않으므로, 처음 크기가 정해질 때(핸들은 있고 보이기 전) 건다.

## 키 바인딩

| 키 | 동작 | 위치 |
|---|---|---|
| 클릭 / Enter | 개체: 탭 열기, 골격 노드: 펼치기/접기(처음이면 읽기) | `MainWindow.ActivateNodeAsync` |
| → / + / * | 아직 읽지 않은 노드 펼치기 | `MainWindow.ShouldExpandLazyNodeOnKey` |
| `F2` / `Del` / `Ctrl+D` | 이름 변경 / 삭제(확인) / 복제 후 열기 | `TreeViewContextMenu.GetShortcutFunction` |
| `Ctrl+N` | DB: 새 쿼리 탭, 타이틀/개체: 같은 종류 새로 만들기 | 〃 |
| `F5` (트리) | 새로고침. 개체 노드는 속한 목록, 프로시저는 참조 다시 분석 | 〃 |
| `F5` (에디터) | 선택 영역(없으면 전체) 실행, GO 배치 지원, 시간 제한 없음 | `TabManager.RunEditorQueryAsync`, `TableViewControl` |
| `Alt+Break` / `Ctrl+Break` (에디터) | 실행 취소(탭을 닫아도 취소) | `TabManager.IsCancelKey` |
| `Ctrl+S` (에디터) | 뷰/함수/프로시저 탭: 정의 저장(그 개체의 ALTER만). 쿼리 탭: 아무것도 안 함 | `TabManager.SaveEditorAsync`, `TableViewControl`(그리드 저장) |
| `F6` (프로시저 에디터) | 참조 분석 → 트리에 반영 | `TabManager.AnalyzeEditorReferencesAsync` |
| `` ` `` | Quick Open(입력란에서는 무시). 최대 `QuickOpenView.MaxResults`(500)개만 보여 주고, 개체가 5천 개를 넘으면 입력이 멈춘 뒤 거른다(↓/Enter는 대기 중인 거르기를 먼저 끝낸다) | `MainWindow.Window_PreviewKeyDown` |
| `Esc` | Quick Open 필터 지우기 → 닫기 | `QuickOpenView` |

`AdvanceDataGrid`는 `DataGrid`를 상속해 Ctrl+C / Ctrl+Shift+C / Ctrl+V / Delete 및 행 번호 헤더, 컨텍스트 메뉴(Copy/Paste/Duplicate/Delete)를 직접 구현한다. 셀 편집 중에는 이 키들을 가로채지 않는다. 읽기 전용 컬럼은 붙여넣기/지우기에서 건너뛴다. 붙여넣기는 값을 모두 변환해 본 뒤(하나라도 실패하면 아무것도 안 바꿈) 대상 행(DataRow)을 먼저 정해 두고 쓴다 — 정렬된 그리드에서 인덱스로 찾으면 엉뚱한 행에 들어갔다. 쓸 값이 없는 줄은 새 행을 만들지 않는다. Duplicate는 숨은 컬럼까지 복사하므로, 그러면 안 되는 값은 `RowDuplicated` 이벤트에서 지운다(테이블 편집 창은 원래 이름 `NamePrev` 등을 지운다). 날짜는 `DataTableExtension.DateTimeFormat`(소수 초 최대 7자리)으로 보여 주고 편집한다.

## 코드 스타일

- 탭 들여쓰기, 파일 스코프가 아닌 중괄호 네임스페이스, C# 12 기본 생성자(`class SqlManager(...)`)와 컬렉션 식(`[]`)을 적극 사용
- 주석과 로그 메시지는 한국어로 작성한다. 버그를 고친 자리에는 "예전에는 ~했다"처럼 이유를 남기는 편이다.
- `#region`으로 큰 클래스를 구획한다 (`SqlManager`는 SQL 객체 종류별로 나뉘어 있음)
- using 그룹 사이에 빈 줄을 두는 정렬 방식을 따른다
- 줄 바꿈은 CRLF
