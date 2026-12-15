# 개선 작업 기록

작성일: 2026-07-28 / 브랜치: `v2`

5개 고질 이슈를 순서대로 처리한다. 각 항목은 **원인 → 수정 → 상태** 로 관리한다.

| # | 이슈 | 상태 |
|---|------|------|
| 1 | 프로세스 2개 이상 띄우면 이전 프로세스가 죽음 | **완료** |
| 2 | 다른 DB로 전환할 때 트리뷰가 안 열림 | **완료** |
| 3 | 저장 프로시저 작업(수정/복제/생성/삭제/이름변경) 편의성 | **완료** |
| 4 | 테이블 편집 팝업 체크박스 / DEL 키 / Save·Run 성능 | **완료** |
| 5 | 트리뷰 전반 성능(초기 로드, SP·테이블 목록) | **완료** |
| 6 | 전체 점검: 버그 조사·수정 + 테스트 프로젝트 신설 (2026-10-08) | **완료** |
| 7 | 대용량 DB 성능 + 기본 글꼴(Proxima Nova) + UI/UX 정리 (2026-10-08) | **완료** |

## 단축키 정리

### 트리 (Object Explorer)

| 키 | 동작 |
|---|---|
| `Enter` | 열기 |
| `F2` | 이름 변경 |
| `Del` | 삭제 (확인 후) |
| `Ctrl+D` | 복제 후 편집기로 열기 |
| `Ctrl+N` | 같은 종류로 새로 만들고 편집기로 열기 |
| `F5` | 해당 노드 새로고침 (개체 노드는 속한 목록, 프로시저는 참조 다시 분석) |
| `→` / `+` / `*` | 아직 읽지 않은 노드 펼치기 |
| `Ctrl+N` (DB 노드) | 새 쿼리 탭 |

### 편집기 탭

| 키 | 동작 |
|---|---|
| `Ctrl+S` | 뷰/함수/프로시저 탭: 저장 (그 개체의 ALTER 문 실행). 쿼리 탭에서는 아무것도 하지 않음 |
| `F5` | 선택 영역 실행 (없으면 전체). 시간 제한 없음 |
| `Alt+Break` / `Ctrl+Break` | 실행 취소 (탭을 닫아도 취소) |
| `F6` | 참조 분석 |

### 전역 / 그리드

| 키 | 동작 |
|---|---|
| `` ` `` | Quick Open |
| `Ctrl+C` / `Ctrl+Shift+C` | 선택 복사 / 전체 복사 |
| `Ctrl+V`, `Del` | 붙여넣기, 셀 비우기 (셀 편집 중에는 텍스트 편집이 우선) |

---

## 1. 다중 프로세스 시 이전 프로세스가 죽는 문제

### 원인 (복합)

1. **WebView2 사용자 데이터 폴더(UDF) 공유**
   `TabManager._userDataFolder`가 `%LOCALAPPDATA%\SqlServerWorkspace` 고정이다. WebView2는 하나의 UDF를 **여러 프로세스가 동시에 쓰는 것을 지원하지 않는다.** 두 번째 인스턴스가 같은 폴더로 환경을 만들면 기존 인스턴스의 브라우저 프로세스가 영향을 받아 에디터 탭이 통째로 죽는다.

2. **`settings.json` 동시 쓰기 충돌**
   `MainWindow`가 3초 주기 `DispatcherTimer`로 `ResourceManager.SaveSettings()`(=`File.WriteAllText`)를 호출한다. `File.WriteAllText`는 `FileShare.Read`로 열기 때문에 두 프로세스의 쓰기가 겹치면 `IOException`이 발생하고, **타이머 콜백에는 예외 처리가 없어 그대로 앱이 종료된다.** 겹칠 확률이 낮아 "갑자기" 죽는 것처럼 보인다.

3. **`File.Create` 핸들 누수**
   `LoadSettings()` / `LoadConnectionInfo()`에서 파일이 없을 때 `File.Create(...)` 반환 스트림을 닫지 않는다. GC 전까지 배타 핸들이 남아 이후 저장이 실패한다.

4. **전역 예외 처리기 부재**
   `App.xaml.cs`가 비어 있어 UI 스레드에서 예외가 하나만 새도 프로세스가 그대로 종료된다. 원인 기록도 남지 않는다.

5. **탭을 닫아도 `WebView2`가 Dispose되지 않음**
   AvalonDock에서 문서를 닫아도 `WebView2`가 살아 있어 브라우저 프로세스가 계속 쌓인다.

6. **상대 경로 사용**
   `connection.json` / `settings.json`을 CWD 기준 상대 경로로 읽고 쓴다. 실행 방식에 따라 파일 위치가 달라진다.

### 수정

- `AppPaths` 신설 — 실행 파일 기준 경로 + CWD에 있던 기존 파일 자동 이관
- `SafeFile` 신설 — 임시 파일 + `File.Move(overwrite)` 방식의 원자적 쓰기, 충돌 시 재시도
- `ResourceManager` — 핸들 누수 제거, 내용이 바뀐 경우에만 저장, 저장 실패 시 로그만 남기고 계속 진행
- `TabManager` — WebView2 UDF를 인스턴스별로 분리. 첫 인스턴스는 뮤텍스를 잡고 `default` 폴더(캐시 재사용), 이후 인스턴스는 `instance-{pid}`. 시작 시 죽은 PID 폴더 정리
- `App` — `DispatcherUnhandledException` / `AppDomain.UnhandledException` / `TaskScheduler.UnobservedTaskException` 처리 + `crash.log` 기록. 단, 메인 창이 뜨기 전 예외는 삼키지 않고 메시지 박스 후 종료(창 없는 좀비 프로세스 방지)
- `MainWindow` — 문서 닫힘 시 `WebView2` Dispose, 최소화 상태에서는 창 위치 저장 안 함

### 추가로 발견해 같이 고친 것

실제로 띄워 보니 **서버 한 곳에 접속하지 못하면 앱이 아예 시작되지 않았다.**
`LoadConnectionInfo()`의 `SelectDatabaseNames()`에서 던진 `SqlException`이 `MainWindow` 생성자를 뚫고 나가면서 창이 만들어지지 못한 것이다(`crash.log`로 확인).

→ 연결별로 `try/catch`를 씌워 한 서버가 실패해도 나머지 연결과 앱 시작은 계속되게 했다.
실패 내용은 `ResourceManager.LoadErrors`에 모아 두었다가 로그 패널이 준비된 뒤 출력한다.

### 검증 결과

| 항목 | 결과 |
|---|---|
| 인스턴스 2개 동시 실행 | 둘 다 정상, 어느 쪽도 죽지 않음 |
| WebView2 폴더 분리 | 1번째 `default`, 2번째 `instance-{pid}` |
| 죽은 인스턴스 폴더 정리 | 재시작 시 `instance-39892` 자동 삭제 확인 |
| 접속 불가 서버 | 시작 실패 → 정상 시작 + 로그에 실패 기록 |
| `crash.log` | 테스트 전 구간 무기록 |

> 참고: 검증 환경에 `localhost` SQL Server가 없어 **에디터 탭을 실제로 여는 경로(WebView2 생성)는 확인하지 못했다.** 폴더 분리 자체는 확인됨.

---

## 2. 다른 DB 전환 시 트리뷰가 안 열리는 문제

### 원인

필터(키워드) 모드에서 트리뷰의 `ItemsSource`는 `TreeNode.Search()`가 만든 **복제 노드**다.
`MainWindow.Border_MouseLeftButtonDown`의 `DatabaseNode` 분기는 `TreeViewManager.MakeDatabaseTree(node)`를 호출하는데, 이 함수만 **전달받은 노드(=복제본)에 직접 자식을 추가**한다. 직후 `Refresh()`가 원본 트리에서 다시 복제를 만들기 때문에 방금 추가한 Table/View/Function/Procedure 노드가 통째로 버려진다 → 두 번째 DB가 안 열림.

반면 `MakeTableTree` / `MakeViewTree` / `MakeFunctionTree` / `MakeProcedureTree`는 `manager.Nodes[0]`에서 **원본 노드를 다시 찾아** 수정하므로 정상 동작한다. "한 DB 안에서는 잘 되는데 DB를 바꾸면 안 된다"는 증상과 정확히 일치한다.

부수적으로 확인된 문제:

- `ResourceManager.ConnectionsNodes`는 `Connections.Select(...)` — **접근할 때마다 새 LINQ 객체**를 반환한다. 그래서 `Refresh()`의 `ReferenceEquals` 가드가 항상 실패하고, 매번 `ItemsSource`가 재할당되어 컨테이너가 전부 다시 생성된다.
- 비필터 모드의 최상위 아이템은 `List<TreeNode>`인데 `ItemTemplate`은 `TreeNode`용(`Name`/`Children`/`Path` 바인딩)이라 최상위 행이 제대로 렌더링되지 않는다. 필터 모드와 데이터 모양이 다르다.
- `SqlManager.Database`가 트리 탐색 도중에만 갱신되어, DB를 바꿔 클릭하면 이전 DB를 향해 쿼리가 나갈 수 있다.

### 수정

- **필터를 복제 대신 `TreeNode.IsVisible` 토글로 변경**
  `TreeNode.Search()`(트리 복제) 제거 → `TreeNode.ApplyFilter()`(제자리 표시 여부 갱신) 도입.
  `TreeViewItem.Visibility`를 `IsVisible`에 바인딩. 클릭 대상이 항상 원본 노드가 되어 이슈 자체가 소멸했고, 확장 상태와 스크롤도 유지된다.
- **트리 루트를 단일 `ObservableCollection<TreeNode>`(`ResourceManager.RootNodes`)로 통일**
  `ItemsSource`는 생성자에서 한 번만 지정. 기존 `ConnectionsNodes`는 `Connections.Select(...)`라 접근할 때마다 새 객체였고, 최상위 아이템 타입도 `List<TreeNode>`라 `TreeNode`용 템플릿과 어긋나 있었다.
- **`GetSqlManager`를 시각 트리 탐색 → 경로 기반으로 교체**
  가상화된 상태에서 `ContainerFromItem`이 null을 반환해 클릭이 조용히 씹히던 경로를 제거.
- **`manager.Database`를 클릭 시점에 노드 경로 기준으로 항상 확정** — DB를 옮겨 다닐 때 직전 DB로 쿼리가 나가던 문제
- `Make*Tree` 4종을 `MakeObjectTree` 하나로 통합. `manager.Nodes[0]`에서 이름으로 원본을 되찾는 코드가 불필요해졌다.
- `SPReferenceAnalyzer`의 3중 `Dispatcher.BeginInvoke` + `Items.Refresh()` + `InvalidateProperty` 갱신 코드 삭제(복제본이 없으니 불필요)
- 새 연결 추가 시 `ResourceManager.RegisterConnection()`으로 즉시 트리에 반영 (예전에는 저장만 하고 노드를 안 만들어 재시작해야 보였다)
- Windows 인증 경로의 노드 경로 버그 수정 — DB 노드 경로에 연결 Id가 빠져 있었고, View/Function/Procedure 자식 경로를 `tableNode.Path` 기준으로 만들고 있었다

### 검증 결과

필터 키워드 `test`를 건 상태에서 실제 클릭으로 확인:

| 항목 | 결과 |
|---|---|
| 최상위 서버 노드 렌더링 | 이름·아이콘 정상 (3개) |
| 1번째 DB(`gaten`) 열기 | Table/View/Function/Procedure 정상 표시 |
| **2번째 DB(`knows`) 열기** | **정상 표시 — 재현되던 버그 해소** |
| 키워드 카드 / 필터 상태 | 유지됨 |
| `crash.log` | 무기록 |

---

## 3. 저장 프로시저 / 테이블 작업 편의성

현재: 트리 우클릭 → Copy / Rename / Remove, DB 노드에서 New Query, Table 노드에서 New Table.

### 확정된 범위 (2026-07-28 사용자 확인)

개선 대상 4가지 전부, **단축키 중심**으로. 컨텍스트 메뉴에도 단축키를 같이 표기한다.

1. **저장** — 지금은 F5로 `ALTER PROCEDURE` 전체를 실행해야 함 → `Ctrl+S`로 저장, 성공/실패 명시
2. **복제 / 새로 만들기** — 복제 후 편집기에 바로 열기, 템플릿 기반 새 SP 생성
3. **이름변경 / 삭제** — `F2` 이름변경, 삭제 확인, 열려 있는 탭 동기화
4. **탐색** — Quick Open(`` ` ``) 개선, SP 본문의 테이블명에서 바로 이동

### 수정

- **`Ctrl+S` 저장 추가** — 편집기 내용을 그대로 실행한다. 객체를 열 때 `CREATE`를 `ALTER`로 바꿔 두므로 그대로 실행하면 수정이 된다. 결과를 `저장 완료 / 저장 실패`로 명시.
  브라우저 기본 동작(페이지 저장)은 `monaco.html`에서 `preventDefault`로 막았다.
- **`Ctrl+N` 새로 만들기** — 서버에 빈 껍데기를 만든 뒤 편집기로 연다. 이렇게 해야 이후 열기/편집/저장 경로가 기존 객체와 완전히 같아진다.
- **`Ctrl+D` 복제** — 이름 입력 후 복제하고 **바로 편집기로 연다**
- **`F2` 이름변경 / `Del` 삭제** — 열려 있던 탭을 닫아 이름 불일치를 막는다. 테이블 삭제·복제는 명시적으로 막고 안내 로그를 남긴다
- **참조 분석에 View / Function / Procedure 추가** — 정규식 방식일 때 비용 때문에 주석 처리되어 있던 부분. 식별자 집합 조회로 바뀌어 사실상 공짜가 됐다
- `TreeViewContextMenu`의 네 벌 중복 코드(Rename/Copy/Remove가 노드 종류별로 복사되어 있던 것)를 하나로 통합. 502줄 → 약 330줄
- 부모 노드 조회를 시각 트리(`item.GetParentNode()`) → 경로 기반(`ResourceManager.FindNode`)으로 교체. 2번과 같은 부류의 실패를 제거

---

## 4. 테이블 편집 팝업 및 성능

### 원인

- **체크박스 더블클릭**: `TableEditView`의 Not Null / Key 는 `DataGridTemplateColumn` 안의 `CheckBox`다. 첫 클릭은 `DataGridCell`이 셀 선택·포커스 이동에 소비하면서 마우스 캡처가 끊겨 `CheckBox`의 Click(=MouseUp)이 발생하지 않는다. 그래서 두 번 눌러야 토글된다.
- **DEL 키**: `AdvanceDataGrid.DataGrid_PreviewKeyDown`이 `Key.Delete`를 **편집 중인지 따지지 않고** 항상 가로채 `DeleteSelectedCells()` 후 `e.Handled = true`로 만든다. 그래서 셀 편집 중(커서 깜빡임)에는 TextBox가 Delete를 못 받아 오른쪽 글자가 안 지워진다.
- **Save 성능**: `TableViewControl.SaveButton_Click`이 `TableDataGrid.ToDataTable()`로 **UI에서 DataTable을 다시 만든다**(모든 값이 string으로 변환됨). 실제로는 그리드가 `table2.DefaultView`에 바인딩되어 있어 원본 DataTable을 그대로 쓰면 된다.
  `SqlManager.TableTransactionV2`는 행마다 `originalTable.Select("key = '...'")`를 호출한다. 식 파싱 + 전체 스캔이라 **O(N²)** 이고, 행마다 `SqlCommand`를 새로 만든다. 또 `GetTableInfo`와 `GetTablePrimaryKeyNames`가 각각 커넥션을 여는데 `GetTableInfo`가 이미 PK 정보를 갖고 있다.
- **Run 성능**: 결과 표시 시 `AdvanceDataGrid`를 새로 만들고 컬럼을 수동 생성. 결과 탭이 늘어날수록 누적된다.

### 수정

- **체크박스 한 번에 체크** — `AdvanceDataGrid.PreviewMouseLeftButtonDown`에서 클릭이 컨트롤에 닿기 전에 셀을 먼저 포커스시킨다. 마우스 캡처가 끊기지 않아 첫 클릭에 토글된다
- **DEL 키** — `Keyboard.FocusedElement`가 `TextBoxBase`면(=커서가 깜빡이는 편집 중) 가로채지 않고 넘긴다. Ctrl+C/V도 같은 가드를 적용
- **`Ctrl+Shift+C` 복구** — `Ctrl+C` 조건이 먼저 걸려 있어 전체 복사가 영원히 실행되지 않던 버그. 판정 순서를 뒤집었다
- **Save 경로에서 UI 왕복 제거** — `TableDataGrid.ToDataTable()`(UI를 훑어 표를 다시 만들고 모든 값을 문자열로 변환)을 없애고, 그리드가 바인딩한 `DataTable`을 그대로 넘긴다. 값 비교와 형 변환도 정확해졌다
- **`TableTransactionV2` O(N²) → O(N)** — 행마다 `originalTable.Select("key = '...'")`(식 파싱 + 전체 스캔)을 호출하던 것을 기본키 사전 조회로 교체. 커맨드도 행마다 새로 만들지 않고 파라미터 값만 갈아 끼운다
- **쿼리 왕복 축소** — `GetTableInfo`가 이미 기본키를 채워 오므로 `GetTablePrimaryKeyNames` 호출 제거
- **결과셋 복사 3벌 → 2벌** — `ExecuteQuery`가 `table`, `table2`, `SelectTable` 세 벌을 들고 있었다. 편집 대상 한 벌 + 비교용 스냅샷 한 벌이면 충분하다
- 기본키가 없는 테이블은 저장 전에 명확히 거절 (예전에는 조용히 전체 DELETE로 이어질 수 있었다)

---

## 5. 트리뷰 / 목록 로딩 성능

### 원인

- `ResourceManager.LoadConnectionInfo()`가 **UI 스레드에서 동기 실행**된다. Windows 인증 연결은 시작 시점에 테이블·뷰·함수·프로시저 목록을 전부 조회한다.
- 모든 `Make*Tree`가 UI 스레드에서 동기 쿼리를 수행한다.
- **SP 탭을 하나 열 때마다** `SelectTableNames()` + `SelectProcedureNames()` + `SelectFunctionNames()`(자동완성용) + `GetObject()` + `SPReferenceAnalyzer`의 `SelectTableNames()` → 쿼리 왕복 4~5회.
- `SPReferenceAnalyzer.IsObjectReferenced`는 테이블 1개당 **정규식 약 25개**를 돌린다. 테이블이 1000개면 SP 하나 열 때 25,000회 매칭이 UI 스레드에서 돈다.
- `Refresh()` 때마다 `ItemsSource` 재할당(2번 항목) + 필터 모드에서는 트리 전체 복제.

### 수정

- **시작 시 DB 조회를 백그라운드로** — `SelectDatabaseNames()`가 UI 스레드를 막고 있었다. 서버 노드를 먼저 띄우고 목록은 백그라운드에서 채운다
- **Windows 인증 연결의 시작 시 선조회 4회 제거** — 껍데기만 만들고 펼칠 때 채운다(SQL 인증 쪽과 동작 통일)
- **객체명 캐시 도입** (`Cache.GetObjectNames`) — 탭 하나 열 때마다 `SelectTableNames` + `SelectProcedureNames` + `SelectFunctionNames`를 다시 조회하던 것을 (연결, DB) 단위로 캐시. `Make*Tree`(명시적 Refresh) 때만 무효화
- **참조 분석: 정규식 25종 → 식별자 집합 1패스** — 테이블이 1000개면 SP 하나 열 때 25,000번 매칭이 UI 스레드에서 돌았다. 본문을 한 번 훑어 `HashSet`을 만들고 조회는 O(1). 죽은 정규식 코드 110줄 삭제
- (2번에서 함께 해결) 키워드 필터의 트리 전체 복제 제거, `Refresh()`의 `ItemsSource` 재할당 제거

### 검증 결과

| 항목 | 이전 | 이후 |
|---|---|---|
| 시작 → 창 표시 (접속 불가 서버 포함) | 12초 | **1.1초** |
| SP 탭 1개 열 때 쿼리 왕복 | 4~5회 | 1회 (첫 탭 이후 캐시) |
| 참조 분석 (테이블 N개) | 정규식 25 × N회 | 본문 1패스 + N회 해시 조회 |

---

---

## 6. 전체 점검: 버그 조사·수정 + 테스트 (2026-10-08)

### 진행 방식

1. 전체 소스를 읽고 의심 지점을 목록으로 만든 뒤, **수정 전 코드로 재현 테스트(probe)를 먼저 돌려** 실제 버그인지 확인했다. 추측만으로 고치지 않았다(아래 표의 "재현" 열).
2. 이전 작업 때 검증 PC에 SQL Server가 없어 확인하지 못한 부분이 많았다. 이번에는 **Docker로 SQL Server 2022를 띄워 실제 서버로 검증**했다.
3. 테스트 프로젝트 `SqlServerWorkspace.Tests`를 새로 만들었다. 실제 `MainWindow`/WebView2/Monaco까지 띄우는 종단 테스트를 포함한다(사용법은 `CLAUDE.md`, `README.md`).

### 수정 전 코드에서 재현으로 확인한 버그

| 영역 | 증상 | 재현 결과 |
|---|---|---|
| 트리 | 트리 가상화가 통째로 꺼져 있음 | 프로시저 3000개 중 **3000개 컨테이너가 모두 생성**(66,066px). App.xaml의 암시적 ScrollViewer 템플릿이 `CanContentScroll`을 넘기지 않음 → 결과 그리드/리스트도 같은 문제 |
| 트리 | 가상화 계산에 머리글 높이 0 | TreeViewItem 템플릿에 `PART_Header`가 없어 `HeaderDesiredSizes = 0,0` |
| 연결 | DB를 클릭하면 저장되는 설정(Database)이 덮어써짐 | `"db1,db2"` 설정이 클릭 후 저장하면 `"db1"`로 바뀜 |
| 에디터 | 역슬래시가 든 본문이 깨짐(저장하면 그대로 반영) | `'C:\temp\new'` → 탭/줄바꿈으로 바뀜, `'\\'` → `'\'` |
| 에디터 | 결과 컬럼 이름이 겹치면 결과 전체 실패 | `SELECT 1 AS id, 2 AS id` → "A column named 'id' already belongs" |
| 에디터 | GO 배치 미지원 | `CREATE TABLE ... GO ...` → "Incorrect syntax near 'GO'" |
| 개체 | 테이블 반환 함수 삭제가 성공으로 보고되지만 남아 있음 | `RemoveFunction('itvf')` → `''` 반환, 개체 그대로 |
| 개체 | 복제가 머리 모양에 따라 실패하거나 엉뚱한 개체를 만듦 | `CREATE PROCEDURE dbo.usp_a` 복제 → "already an object named"; sp_rename된 프로시저 복제 → **옛 이름 개체를 조용히 다시 만들고 성공 보고** |
| 테이블 | Save를 두 번 누르면 추가한 행이 또 들어감 | 3행 → 5행 |
| 테이블 | 계산 컬럼이 있으면 저장 불가 | "The column "b" cannot be modified because it is ... computed" |
| 테이블 | geography/hierarchyid/sql_variant 컬럼이 있으면 테이블을 열 수 없음 | "DataReader.GetFieldType(1) returned null", 형식 변환 예외 |
| 테이블 | 스키마가 다른 같은 이름 테이블의 컬럼이 섞임 | `dbo.t`(id) + `s.t`(x,y) → `id,x,y` |
| 테이블 | 형식 문자열이 실행할 수 없는 DDL | `smallint(5,0)`, `float(53,)`, `money(19,4)`, `varchar(-1)` |
| 테이블 탭 | 탭 재표시 때 재초기화 시도 | "WebView2 was already initialized with a different CoreWebView2Environment" |

### 고친 것 — 트리 (Object Explorer)

- **가상화 복구**: ScrollViewer 템플릿에 `CanContentScroll` 전달(실현 컨테이너 3000 → 47), TreeViewItem 템플릿을 기본 골격(`PART_Header` + `ItemsHost`)으로 재작성
- **선택 표시**: 선택 노드 배경 강조. 예전에는 F2/Del/Ctrl+D 대상이 보이지 않았다
- **더블클릭**: 두 번째 클릭을 무시. 예전에는 펼쳤다가 바로 접혀 "안 열리는 노드"처럼 보였다
- **지연 로딩 재작성**(`TreeViewManager.LoadChildrenAsync`): 조회를 백그라운드로(느린 서버에서 UI 멈춤 제거), 진행 표시 `(loading...)`, 같은 노드 동시 로딩은 한 번만, 빈 목록도 `IsLoaded`로 기억(매 클릭 재조회 제거), 새로고침 시 같은 노드 유지(펼침/선택/참조 보존), 자식 컬렉션 일괄 교체
- **펼침 화살표**: 아직 읽지 않은 노드에도 표시(`CanExpand`), 화살표로 펼쳐도 지연 로딩, →/+/* 키로도 펼침(WPF는 자식이 없으면 이 키를 무시)
- **Windows 인증 구조 통일**: 서버 → DB 구조. 예전에는 DB 노드가 최상위라 DB를 비우면 경로가 깨지고(Table을 DB 이름으로 읽음), 여러 DB를 못 쓰고, 참조 분석·External Explorer가 그 연결을 찾지 못했다
- **경로 이스케이프**(`TreePath`): 이름에 `/`가 있어도 DB/부모 해석이 어긋나지 않음
- **스키마 지원**: dbo가 아닌 개체는 `schema.name`으로 표시하고 열기/복제/이름변경/삭제가 그 스키마로 동작. 예전에는 목록에만 있고 열면 빈 에디터였다
- **서버 노드 메뉴 신설**: Refresh / Edit Connection / Remove Connection. 예전에는 연결을 지우려면 `connection.json`을 직접 고쳐야 했다
- 참조 분석이 같은 이름의 다른 DB 프로시저 노드에 붙던 문제, 참조 노드에서 이름변경/삭제 후 목록이 갱신되지 않던 문제
- 이름변경/복제/새로 만들기 후 새 노드를 선택해 화면에 보여줌(가상화된 항목도), F5를 개체 노드에서 누르면 그 목록을 새로고침
- View > Object Explorer를 누르면 빈 패널이 새로 생기던 문제, DB 새로고침이 객체 이름 캐시를 버리지 않던 문제, 뷰 목록 정렬 누락
- 서버 노드 이름을 `server (user)`로 표시(예전에는 무작위 Id `server_aB3x`)
- 필터 입력란에서 `` ` ``를 치면 Quick Open이 뜨던 문제, 키워드를 `;`로 여러 개 입력

### 고친 것 — 에디터 탭

- **탭이 자기 DB에 고정**: 공유 연결의 Database를 바꿔 쓰던 구조 때문에, 다른 DB를 클릭하면 **이미 열린 탭의 Ctrl+S/F5/Save가 그 DB로 나갔다**. 탭마다 DB가 정해진 연결 사본을 쓴다
- **탭 식별**: 제목이 아니라 (연결, DB, 종류, 이름) 키로 식별. 다른 DB/서버의 같은 이름 개체를 열면 엉뚱한 탭이 선택되던 문제. 제목이 겹치면 `(db)`를 붙임
- **에디터 텍스트 전달**: JSON 문자열 리터럴(순수 ASCII)로 전달. 자동완성 목록도 객체 리터럴로
- **CREATE→ALTER**: 정의문 머리만 바꿈(PROC/VIEW/TRIGGER 포함). 예전에는 본문의 주석/동적 SQL 문자열까지 바꾸고, `CREATE PROC`/`CREATE VIEW`는 그대로 둬 저장하면 "이미 있는 개체" 오류
- **F6 참조 분석 연결**: 문서에는 있었지만 실제로는 연결되어 있지 않았다(`AddReferenceAnalysisKeyBinding` 미사용)
- **F5 실행**: 백그라운드 실행(UI 멈춤 제거), GO 배치(`GO n` 반복 포함), 오류 배치 번호 표시, 오류 전까지의 결과는 표시, 영향 행 수 표시, 이전 실행의 결과 탭 정리. `exec`로 시작하면 따로 파라미터를 잘라 실행하던 경로 제거(기본값 파라미터 생략, `@a=1` 형식, 결과셋 여러 개에서 실패)
- **Ctrl+S 저장**: GO 배치 지원, 줄 바꿈 정규화(`\r\r\n` 방지)
- 브라우저 단축키(Ctrl+R 새로고침 → 편집 내용이 DB 내용으로 덮어써짐, Ctrl+P 등) 차단, Monaco 준비 완료 신호를 기다린 뒤 텍스트 설정(CDN 로딩이 늦으면 빈 에디터), 초기화 중 탭을 닫으면 대기 작업을 끝냄
- New Query는 누를 때마다 새 탭(`db : Query n`)

### 고친 것 — 테이블 탭 / 그리드

- **저장 재작성**(`SaveTableChanges`): 행 상태로 추가/수정/삭제 구분, 원래 키로 수정/삭제, 한 트랜잭션, 다른 곳에서 바뀐 행이면 전체 되돌림, Identity/계산/rowversion/UDT 컬럼 제외, 빈 칸은 INSERT에서 빼 DEFAULT 적용, 조인/별칭이 섞인 결과나 PK가 빠진 결과는 저장 거절. 저장 후 다시 조회
- 처음 열 때 `SELECT TOP (1000) * FROM [schema].[name]`(예전에는 전부 읽어 큰 테이블은 앱이 멈췄다). 예약어/공백 이름 테이블도 열림
- 저장 직전 편집 중인 셀을 확정(예전에는 마지막으로 고친 셀이 빠질 수 있었다)
- Where/Order: `'` 이스케이프, `NULL` → `IS [NOT] NULL`, 컬럼 이름 감싸기, 유니코드 컬럼은 `N'...'`, 테이블 정보 읽기 전에 체크하면 예외 나던 문제
- 형식 매핑/형식 문자열 수정, 메타데이터를 개체 ID로 조회(스키마 혼동 제거, 컬럼 순서 보장)
- 그리드: 이름에 `.`/`]`/`,`가 있는 컬럼에서 결과 표시 자체가 실패하거나 새 행 확정 시 예외 → 그런 컬럼은 순서로 읽기 전용 바인딩. 붙여넣기(빈 칸 → NULL, 읽기 전용 건너뜀), 셀 선택 상태에서 컨텍스트 메뉴 동작, 정렬 순서대로 전체 복사, 날짜 밀리초/바이너리 복사 형식, 클립보드 사용 중 오류 재시도

### 고친 것 — 개체 작업

- 복제: 정의문 머리만 바꿔 새로 만든다. 이름변경: sp_rename 뒤 정의문 머리를 새 이름으로 ALTER(한 트랜잭션) — sp_rename만 하면 정의문에 옛 이름이 남아, 나중에 열어 저장하면 옛 이름으로 ALTER가 나갔다(리뷰 후 방식 변경, 아래 참고)
- 삭제: 모든 함수 형식, 모든 스키마. 없는 개체면 오류를 보고
- 이름/값을 SQL에 문자열로 넣던 곳을 파라미터/`QUOTENAME` 방식으로 교체(작은따옴표가 든 이름·설명에서 실패)
- 테이블 편집: PK 비교를 순서 무관 구성 비교로(예전에는 순서만 달라도 PK를 다시 만들며 **참조하는 FK를 조용히 전부 삭제**), FK를 지워야 하면 목록을 보여주고 확인, 기존 PK의 CLUSTERED 여부 유지, 바뀌지 않은 컬럼에는 ALTER하지 않음, 키 없는 새 테이블 DDL 오류

### 고친 것 — 연결 / 기타

- 접속 문자열을 빌더로 생성(`;`/`=`가 든 비밀번호), DB마다 유휴 연결을 붙잡던 `Min Pool Size=2` 제거, `APP_NAME()`에 앱 이름
- **비밀번호를 DPAPI로 암호화해 저장**. 예전 평문 파일은 읽은 뒤 암호화해 다시 저장. 다른 PC에서 만든 파일은 비밀번호만 Edit Connection으로 다시 입력(로그로 안내)
- 연결 추가 창: 빈 서버/사용자 검사, Esc로 닫기. 연결 수정 시 같은 서버/계정이면 Id 유지(서버가 바뀌면 새 Id, 리뷰 후 수정)
- Quick Open: 다른 서버의 같은 이름 DB 목록이 섞이고 그 서버로 열리던 문제, 목록이 앱을 다시 켤 때까지 갱신되지 않던 문제, DB 노드를 직접 눌러야만 동작하던 문제
- External Explorer: 서버/DB 선택(예전에는 트리에서 마지막으로 누른 DB로 조회), 빈 곳 더블클릭 등 NullReference, 없는 폴더 예외, 패턴 매칭이 탐욕적이던 문제
- 메인 창을 닫으면 종료(External Explorer 창이 남아 프로세스가 살아 있던 문제), Exit가 정리 없이 강제 종료하던 문제, 창 위치를 닫을 때 저장·보조 모니터 위치 복원
- 로그 패널 줄 수 제한(오래 켜 두면 느려짐), 다른 스레드에서 로그 기록 가능, 최근 로그 복사가 빈 로그에서 예외
- **글꼴**: Meiryo UI만 쓰면 역슬래시가 ¥로 그려져 경로/ESCAPE 문자가 틀려 보였다 → `Segoe UI, Meiryo UI`
- 트리 접근성: 항목 이름을 노드 이름으로(예전에는 형식 이름 `TreeNode`), 읽기 전 지연 노드를 "펼칠 수 있음"으로 보고(`LazyTreeView`, 예전에는 잎으로 보고되어 화면 낭독기로 펼 수 없었다)
- 이름 입력/연결 창을 Esc로 닫기

### 독립 리뷰 후 추가로 고친 것

다른 리뷰 에이전트가 바뀐 코드를 독립적으로 검토해 12건을 지적했다. 코드로 하나씩 확인했고 모두 실제 문제라 고쳤다(대소문자 구분 DB의 탭 키는 문서화만). 그 과정에서 AvalonDock 레이아웃 문제 2건을 더 찾았다.

| # | 문제 | 고친 내용 |
|---|---|---|
| 1 | **쿼리 탭에서도 Ctrl+S가 편집기 전체를 실행** — F5로 일부만 실행하던 탭에서 습관처럼 Ctrl+S를 누르면 적어 두기만 한 `DELETE`까지 실행 | Ctrl+S는 뷰/함수/프로시저 탭에서만. 정의 머리(CREATE/ALTER)가 하나 이상 있고 모두 그 탭의 개체여야 실행(`SqlScript.ValidateObjectSaveScript`) |
| 2 | **테이블 탭 저장 대상이 "쿼리 어디서든 첫 FROM"이고 DB 부분은 버림** — `OtherDb.dbo.t`를 조회해 고치면 이 탭 DB의 `t`가 바뀜. 하위 쿼리/UNION/조인/별칭 결과도 이름만 맞으면 엉뚱한 행에 저장 | 저장은 테이블 하나를 읽는 단순 SELECT일 때만(`SqlScript.FindEditableTable`): 컬럼/`*`만 고름, FROM 테이블 하나, DB를 적었으면 이 탭의 DB. 그 외는 읽기 전용 + 이유 안내 |
| 3 | **`BEGIN TRAN`이 연결 풀에 열린 채 남음** — 잠금을 쥔 채 남았다가 연결이 재사용될 때 조용히 롤백(나중의 COMMIT은 실패). 30초 시간 제한으로 긴 스크립트가 중간에 끊김 | 실행이 끝나면 `@@TRANCOUNT`를 보고 롤백 + 경고. 사용자 SQL은 시간 제한 없음, Alt+Break/Ctrl+Break나 탭 닫기로 취소 |
| 4 | **정렬된 그리드에 붙여넣으면 엉뚱한 행을 덮어씀** — 새 행이 정렬로 위로 가면서 화면 순서(인덱스)가 밀림 | 대상 행(DataRow)을 먼저 정해 두고 씀. 값 변환이 하나라도 실패하면 아무것도 바꾸지 않음 |
| 5 | **PK 변경이 트랜잭션이 아님** — 새 PK 만들기가 실패하면 PK·FK만 지워진 채 남음. 키 컬럼 이름만 바꿔도 PK 변경으로 보고 FK 삭제를 물음 | FK 삭제/PK 삭제/PK 생성을 한 트랜잭션으로. 이름 변경 뒤에 서버의 PK를 읽어 비교 |
| 6 | **Edit Connection이 서버를 바꿔도 Id 유지** — prod→dev로 바꾼 뒤 트리에서 개체를 열면 prod에 연결된 예전 탭이 열려 저장이 prod로 나감 | 서버/인증/계정이 바뀌면 그 연결의 탭을 (확인 후) 닫고 새 Id. 비밀번호만 바뀌면 열린 탭에도 반영 |
| 7 | **connection.json 데이터 손실** — 풀지 못한 비밀번호를 `""`로 다시 저장(다른 Windows 계정으로 한 번 실행하면 비밀번호가 지워짐), JSON이 깨지면 다음 저장 때 목록 전체를 덮어씀 | 풀지 못한 값은 그대로 다시 저장. 깨진 파일은 `connection.json.broken-날짜시각`으로 보관, 읽지 못한 파일은 그 실행에서 저장하지 않음 |
| 8 | **저장 후 다시 조회가 실패하면 행이 '추가됨'으로 남아** Save를 또 누르면 두 번 들어감. 다시 조회가 편집기의 아무 SQL(INSERT 포함)을 다시 실행 | 커밋 직후 `AcceptChanges`. 저장할 수 있는 결과는 단순 SELECT뿐이라 다시 조회도 그 SELECT만 |
| 9 | **날짜 셀을 편집하면 밀리초가 0으로 저장** — 초까지만 보여 주는 형식이 편집에도 쓰임 | `yyyy-MM-dd HH:mm:ss.FFFFFFF`(있는 만큼만, 최대 7자리). DateTimeOffset도 |
| 10 | 서버 노드 F5가 설정한 DB 목록을 무시 | 설정이 있으면 그 목록 유지 |
| 11 | **F5 두 번 빨리 누르면 두 번 실행**(INSERT가 두 번) — 실행 중 표시를 편집기 텍스트를 읽은 뒤에 세움 | 텍스트를 읽기 전에 세움(`EditorTabContext.TryBeginRun`) |
| 12 | 띄우거나 나눈 탭을 못 찾아 같은 개체 탭이 하나 더 열림 / 컬럼 삭제가 그리드에서 고친(저장 전) 이름으로 지움(Phone2를 Phone으로 고쳐 쓴 행을 지우면 실제 Phone이 지워짐) / 뷰 이름 변경이 인덱스·INSTEAD OF 트리거·권한·확장 속성을 잃음 | 탭은 레이아웃 전체에서 찾음(`GetAllDocuments`). 컬럼은 서버의 원래 이름으로 지움. 이름 변경은 sp_rename + 머리 ALTER로 바꿔 개체가 그대로 유지됨 |

리뷰를 고치며 추가로 찾은 것:

- **탭을 끌어 창을 나눈 뒤 원래 창을 비우면, 그 뒤로 여는 탭이 화면에 나타나지 않음** — AvalonDock이 빈 창(`EntryDocumentPane`)을 레이아웃에서 떼어 내는데 앱은 그 창에 탭을 계속 넣었다. 로그 패널을 다른 곳으로 옮기면 쿼리 결과도 같은 이유로 보이지 않았다(`StatusPanel`). → `MainWindow.DocumentPane` / `ResultPane`이 레이아웃에 붙어 있는 창을 고르고, 없으면 아래 창을 다시 붙인다
- 테이블 편집 창: 새 행의 이름을 두 번 고치면 새 컬럼을 추가하지 않고 없는 컬럼의 이름을 바꾸려 함, 비어 있던 설명을 a → b → a로 고치면 저장되지 않음(편집할 때마다 Prev 값을 덮어씀)
- 정의문을 다시 실행할 때 원래의 `ANSI_NULLS`/`QUOTED_IDENTIFIER` 설정을 잃음 — 이 설정을 끈 채 만든 옛 프로시저는 열어서 저장하는 순간 `= NULL` 비교나 `"문자열"`의 뜻이 바뀌었다. 편집기에 `SET ... OFF`를 붙여 열고, 이름 변경/복제도 원래 설정으로 실행
- sp_rename(SSMS의 이름 바꾸기 포함)으로 바뀐 개체를 열면 머리에 옛 이름이 남아 저장이 옛 이름으로 나감 → 열 때 실제 이름으로 고침
- 그리드의 붙여넣기 오류 창, 테이블 편집 창의 확인 창이 메인 창 뒤에 가려질 수 있음 → 활성 창을 소유자로

### 2차 리뷰 후 추가로 고친 것

고친 코드를 다시 독립 리뷰에 맡겨 10건을 더 찾았다. 리뷰어가 확인하지 못한 두 가지는 실제 서버로 확인했다: `CREATE OR ALTER`는 정의문에 `CREATE`로 저장되므로 복제가 덮어쓰는 경로는 실제로는 없었고(그래도 막아 둠), 스키마 없는 `ALTER`가 기본 스키마의 다른 개체를 바꾸는 것은 재현됐다.

| # | 문제 | 고친 내용 |
|---|---|---|
| 1 | **테이블 편집 창에서 복제한 행을 지우면 원본 컬럼이 지워짐** — 그리드의 Duplicate가 숨은 원래 이름(NamePrev)까지 복사해, 복제한 행의 Delete가 원본 컬럼을 `DROP`, Save는 원본 이름을 바꿈(1차 수정에서 원래 이름으로 지우게 바꾸면서 생긴 회귀) | 복제한 행은 새 컬럼으로 만든다(`AdvanceDataGrid.RowDuplicated`에서 Prev 값을 지움). 같은 원래 이름을 가리키는 행이 둘이면 저장/삭제 거절 |
| 2 | 롤백 명령이 30초 제한에 걸리거나 실패하면 "트랜잭션 없음"으로 보고 | 롤백도 시간 제한 없음. 실패하면 연결 풀을 비우고(서버가 롤백) 알림 |
| 3 | 복제가 `CREATE OR ALTER` 머리를 그대로 두면 같은 이름 개체를 덮어쓸 수 있음 | 복제는 항상 `CREATE` |
| 4 | **개체 탭 Ctrl+S가 GO 뒤의 다른 문장도 실행** — 정의 뒤에 적어 둔 `EXEC dbo.usp_purge` 같은 테스트 실행, `DROP`이 저장할 때 돎 | 정의·SET ANSI_NULLS/QUOTED_IDENTIFIER·확장 속성 배치만 실행하고 나머지는 건너뛴 뒤 알림(`SqlScript.PrepareObjectSaveScript`) |
| 5 | 기본키를 바꾸면 UNIQUE 키를 참조하는 외래키까지 지움(원래 코드부터 있던 문제) | 기본키를 참조하는 외래키만 지움 |
| 6 | 그리드 저장 허용 범위가 아직 넓음 — `GROUP BY ROLLUP` 소계 행(실제 키를 담음), `SELECT id, NULL`/`SELECT a, a`처럼 앱이 이름을 지어 붙인 컬럼(`Column2`, `a_2`)이 같은 이름의 실제 컬럼에 저장될 수 있음 | GROUP BY/HAVING, 값, 같은 컬럼 두 번, `*`와 컬럼 섞기 거절. 지은 이름은 표시를 남겨 저장 대상에서 제외(`SqlManager.IsGeneratedColumnName`) |
| 7 | **스키마 없는 ALTER가 다른 스키마의 개체를 바꿈** — 기본 스키마가 `sales`인 계정으로 `dbo.usp_x`(정의문 머리 `CREATE PROCEDURE usp_x`)를 열어 저장하면 `sales.usp_x`가 바뀜(실제 서버로 재현) | 열 때와 저장할 때 머리에 실제 스키마를 붙임 |
| 8 | 읽기 전용 컬럼에만 붙여넣어도 줄 수만큼 빈 새 행이 생겨 저장하면 `DEFAULT VALUES`로 들어감 | 쓸 값이 있는 줄만 새 행 |
| 9 | 머리 고치기 실패가 트랜잭션 전체를 끝내면(XACT_ABORT, 교착) 이름 변경까지 되돌려지고 알기 어려운 오류 | 그 경우 이름만 다시 바꿈 |
| 10 | 자동 숨김(가장자리 탭)으로 둔 결과 탭은 지워지지 않아 옛 결과가 쌓임 | 같이 지움 |

### 테스트 중 새로 찾은 문제

- **U+2028(줄 구분자)이 든 텍스트를 에디터에 넣으면 에디터 탭이 통째로 멈춤**: Monaco가 `confirm()` 창(unusual line terminators)을 띄워 스크립트 응답이 오지 않고, 이후 저장/실행/텍스트 읽기가 모두 대기. 웹 페이지에서 복사한 SQL에 흔히 섞인다 → `unusualLineTerminators: 'off'`, 텍스트는 순수 ASCII로 전달, 모든 스크립트 호출에 시간 제한
- 가상화된 트리에서 모델의 `IsSelected`를 먼저 바꾸면 `TreeView.SelectedItem`이 따라오지 않음 → 컨테이너를 만든 뒤 선택
- WPF가 자식 없는 TreeViewItem의 →/+/* 키를 무시 → 지연 노드를 키보드로 못 펼침

### 검증 결과

| 항목 | 결과 |
|---|---|
| 테스트 | **524개 전부 통과**(단위 / SQL Server 2022 통합 / 실제 MainWindow UI / WebView2+Monaco 종단), 약 1분 20초. 1·2차 리뷰 수정분 111개 추가 |
| 실제 앱 실행 | 격리 폴더(`SSW_DATA_DIR`) + Docker SQL Server로 앱을 띄워 UI 자동화로 트리 조작(프로시저 1,503개 중 46개만 컨테이너 생성), 평문 비밀번호가 `dpapi:`로 자동 이관됨, 오류 로그 없음 |
| 화면 확인 | 트리(선택 강조, 지연 화살표, 참조 노드, 필터), 테이블 탭(예약어 테이블, 형식 머리글, 한글/역슬래시)을 렌더링해 확인 |

### 바뀐 동작 (사용자가 알아야 할 것)

- 테이블 탭은 처음에 **상위 1000행**만 읽는다. 전부 보려면 편집기에서 `TOP (1000)`을 지우고 Run
- New Query는 누를 때마다 새 탭을 연다
- 서버 노드 이름이 `서버 (사용자)`로 보이고, Windows 인증 연결도 서버 노드 아래에 DB가 나온다
- dbo가 아닌 개체는 `schema.name`으로 보인다
- 쿼리 탭에서 `Ctrl+S`는 아무것도 실행하지 않는다(실행은 F5). 개체 탭의 `Ctrl+S`는 그 개체의 정의만 저장하고, 정의 뒤에 GO로 적어 둔 다른 문장은 실행하지 않는다(로그로 알림)
- F5/저장은 시간 제한이 없다. 멈추려면 `Alt+Break`(또는 `Ctrl+Break`)나 탭 닫기
- **`BEGIN TRAN`은 같은 실행(F5) 안에서 `COMMIT`까지 해야 한다.** 열린 채로 끝나면 롤백하고 경고한다(SSMS처럼 탭마다 연결을 붙잡지 않으므로)
- 테이블 탭 그리드는 테이블 하나를 읽는 단순 SELECT 결과만 저장된다(조인/식/별칭/다른 DB 결과는 읽기 전용)
- 연결의 서버/계정을 바꾸면 그 연결로 연 탭이 닫힌다(확인 후)
- `connection.json`의 비밀번호가 암호화된다(같은 PC·같은 Windows 계정에서만 풀림)
- 기본키를 바꿀 때 참조하는 FK가 있으면 확인창이 뜬다(삭제한 FK는 예전처럼 다시 만들지 않음)

### 남은 것 / 제안

- 실행(F5)을 넘나드는 트랜잭션은 지원하지 않는다. 필요하면 탭마다 연결을 붙잡는 방식(SSMS와 같음)으로 바꿔야 한다
- 대소문자를 구분하는 DB에서 `dbo.T`와 `dbo.t`는 같은 탭/노드 키가 된다(키를 대소문자 무시로 비교)
- 테이블 편집 창(컬럼 변경)은 UI 스레드에서 실행되고 명령 시간 제한(30초)이 그대로다. 큰 테이블의 형식 변경/PK 생성은 시간이 걸리면 실패하고 되돌려진다
- ~~Monaco를 CDN에서 받으므로 오프라인에서는 에디터가 뜨지 않는다~~ → 7번에서 앱에 포함
- PK 변경 시 삭제한 FK를 다시 만드는 기능은 없다

## 7. 대용량 DB 성능 + 글꼴 + UI/UX (2026-10-08)

요청: 테이블/프로시저가 아주 많은 기업용 DB에서 전체적으로 심하게 느림. 기본 글꼴을 Proxima Nova로. UI/UX/디자인 손보기.

### 측정 방법

- Docker SQL Server 2022에 큰 DB를 만들어 쟀다(`SqlServerWorkspace.Tests/Perf/CreateLargeDatabase.sql`): 테이블 20,001개(dbo + 스키마 12개), 뷰 3,999개, 함수 6,000개, 프로시저 40,000개, 300컬럼 × 2,000행 테이블 1개
- `LargeDatabaseBenchmark`(환경 변수 `SSW_TEST_SQL` + `SSW_PERF_DB`일 때만 돈다). 트리는 DB 노드를 펼친 실제 사용 상태로 잰다. 화면 스크롤은 레이아웃 시간만 잰다(원격 데스크톱에서는 한 번 그릴 때마다 프레임 대기 약 31ms가 섞인다)

### 가장 큰 원인: 트리 키워드 필터 (수십 초 멈춤)

- 원인: 걸러낸 노드를 `TreeViewItem.Visibility = Collapsed`로만 숨겼다. 가상화 패널은 화면을 채울 만큼 항목을 만들어야 하는데 숨긴 항목은 높이가 0이라, 4만 개 중 몇 개만 남는 키워드를 넣으면 숨긴 항목의 컨테이너를 거의 전부 만들었다(키워드를 뺄 때도, 코드로 노드를 선택할 때도 같은 일이 일어났다)
- 수정: 자식 목록마다 컬렉션 뷰 필터(`CollectionViewSource.GetDefaultView(children).Filter`)로 걸러낸 노드를 목록에서 뺀다. 키워드가 없으면 뷰 필터를 떼어 원래대로 돌린다. 필터 중에 새로 읽은 목록에도 건다
- 결과(프로시저 4만 개를 펼친 상태)

| 동작 | 전 | 후 |
|---|---|---|
| 키워드 추가 | 26.6초 | 0.08초 |
| 키워드 제거 | 50.1초 | 0.10초 |
| 코드로 노드 선택(이름 변경/복제 뒤 등) | 10.4초 | 0.12초 |

### 그 밖의 성능 개선

| 항목 | 전 | 후 | 방법 |
|---|---|---|---|
| 프로시저 목록(4만) 펼치기 | 456 ms | 200~300 ms | INFORMATION_SCHEMA 대신 `sys.objects`를 직접 읽음 |
| 이름 캐시 읽기(4종) | 420 ms | 220~330 ms | 네 번 조회 → 한 번 읽어 종류별로 나눔(`SelectAllObjectNames`) |
| 처음 프로시저 펼치기(참조 분석) | 366 ms | 60 ms | 목록을 펼치면 이름 캐시와 색인을 백그라운드로 미리 만든다(`Cache.Prefetch`) |
| 목록 새로고침 뒤 캐시 | 캐시 전체를 버려 다음 탭 열기/참조 분석 때 4종을 다시 읽음 | 그 종류만 바꿈(`Cache.Update`) | |
| 참조 분석 10회 | 243 ms | 35 ms | 이름 → 개체 색인(`ObjectNameIndex`) |
| 자동완성 데이터 | 제안 객체 7만 개(4.6 MB)를 넘기고, 키마다 전부 Monaco에 돌려줌 | 이름 배열 1.2 MB, 입력 낱말로 걸러 최대 200개 | |
| 에디터 탭 초기화(두 번째부터) | 1.1초(CDN) | 0.2초 | Monaco를 앱에 포함 |
| 프로시저 탭 열기(두 번째부터) | 0.6초 | 0.26~0.34초 | 위 두 가지 |
| Quick Open | 4만여 개를 전부 목록에 넣고 글자마다 다시 거름 | 앞 500개만 표시, 5천 개가 넘으면 입력이 멈춘 뒤 거름 | |
| 넓은 테이블(300컬럼) 세로 스크롤 20페이지 | 3.56초 | 0.76초(프레임 대기 포함) | 컬럼 가상화, 셀 만드는 비용 축소(`SqlDataGridTextColumn`) |
| 트리 아이콘 | 컨테이너가 재사용될 때마다 SVG 경로 문자열을 다시 해석 | 문자열마다 한 번 만들어 얼린 Geometry/Brush 공유(`IconCache`) | |

같이 고친 것

- 백그라운드 조회가 새로고침보다 늦게 끝나면 새로고침 전 목록이 캐시에 다시 들어앉던 경쟁 상태 → 캐시 값에 세대를 붙여 옛 결과는 버림
- Quick Open에서 빠르게 치고 바로 Enter/↓를 누르면 직전 목록의 첫 항목이 열릴 수 있던 것 → 대기 중인 거르기를 먼저 끝냄
- `Common.BeginActivity`를 UI 스레드가 아닌 곳에서 부르면 예외 → 아무것도 하지 않음
- 에디터를 가상 호스트(https 주소)로 띄우자 WebView2의 SmartScreen이 주소 평판을 인터넷으로 확인하느라 탭 초기화가 가끔 2초 넘게 걸림(3번 중 2번) → 앱 파일만 띄우므로 평판 확인을 끔(`IsReputationCheckingRequired = false`), 이후 3번 모두 0.2초

### 글꼴

- `BaseFont` = `Proxima Nova, Segoe UI, Malgun Gothic`, 크기 13. Proxima Nova는 상용 글꼴이라 앱에 넣지 않았다. 설치된 PC에서만 쓰이고, 없으면 Segoe UI, 한글은 맑은 고딕으로 그린다
- SQL을 보여 주는 곳(에디터, 테이블 편집 창의 SQL 미리 보기)은 고정폭(Consolas)

### UI/UX

- **상태 표시줄**(창 아래): 실행/저장/조회/목록 읽기가 진행 중이면 보라색으로 바뀌고 "usp_x 실행 중… 3.2초 · Alt+Break로 취소"처럼 걸린 시간을 보여 준다. 끝나면 마지막 작업과 걸린 시간, 오른쪽에는 지금 탭의 서버/DB
- **트리**: 행 높이 24, 마우스 올림 강조, 선택 색, 목록 노드 옆에 개체 수(예: `Procedure 40,000`), 읽는 중 표시, 필터 입력란의 돋보기와 안내 문구, 키워드 카드(알약 모양 + ×, 줄을 바꿔 쌓임)
- **그리드**: NULL은 흐린 기울임꼴 `NULL`(빈 문자열과 구분), 바이너리는 `0x…`, 숫자는 오른쪽 정렬, 줄무늬 행, 긴 글자 컬럼은 최대 너비 480(…로 줄임), 선택 셀 테두리
- **테이블 탭 도구 모음**: Run/Save 강조, 묶음 구분선, 툴팁
- **로그**: 시각/탭 이름은 흐리게, 패널 폭에 맞춰 줄 바꿈
- **Quick Open**: 아이콘과 종류(Table/View/…), 개수 안내("앞 500개만 표시 · 전체 70,000개 (더 입력해 좁히세요)")
- **대화상자**(연결, 이름, 테이블 편집, External Explorer): 흐린 이름 + 입력란으로 정리, OK/Make/Search는 보라 강조 버튼, 연결 창은 Enter로 OK, External Explorer 목록 필터에 안내 문구
- **제목 표시줄**도 어둡게(Windows 10 20H1 이상/11, `WindowTheme`). 예전에는 본문은 어두운데 제목 표시줄만 흰색이었다
- 다크 테마 색 토큰 정리(`PanelBackground`, `MutedForeground`, `DarkBorder` 등), 버튼/메뉴/체크박스/리스트 스타일 정리
- 입력란의 Padding이 먹지 않던 문제(앱의 ScrollViewer 템플릿이 Padding을 버림) → 입력한 글자가 돋보기 아이콘 위에 겹쳐 그려지던 것

### 검증 결과

| 항목 | 결과 |
|---|---|
| 테스트 | **555개 전부 통과**(+ 성능 측정 3개는 `SSW_PERF_DB`가 있을 때만), 약 1분 25초. 이번에 31개 추가(캐시 세대/동시 조회/미리 읽기, 이름 색인, 필터의 컬렉션 뷰·가상화, 배지, 상태 표시줄, NULL/바이너리 셀, 컬럼 가상화, Quick Open 상한/대기 중 거르기, 앱에 포함된 Monaco를 인터넷 없이 띄우는지, 어두운 제목 표시줄 등) |
| 화면 확인 | 트리/필터/테이블 탭/Quick Open/대화상자 4개를 렌더링해 전후 비교. 실제 앱(격리 데이터 폴더)을 띄워 4만 개 목록 펼치기·참조 노드·테이블 목록을 UI 자동화로 조작(오류 로그 없음, 컨테이너 41개만 생성) |

### 바뀐 동작

- 에디터가 인터넷 없이 뜬다. Monaco 0.30.1이 `Resources/monaco`(약 3.2MB, MIT)에 들어 있고, WebView2가 `Resources` 폴더를 가상 호스트(`https://editor.ssw.example/`)로 연다
- Quick Open은 최대 500개까지 보여 준다(더 입력해 좁힌다)
- 자동완성 목록은 입력한 낱말로 거른 최대 200개다
- 그리드에서 NULL이 `NULL`로 보인다(편집할 때는 빈 칸)
- 테이블 편집 창의 `Text` 버튼 이름이 `Copy SQL`로 바뀌었다(동작은 같다: CREATE 문 복사)

### 남은 것 / 제안

- 넓은 테이블의 가로 스크롤은 컬럼 가상화 때문에 페이지당 50~65 ms로 예전(33 ms)보다 조금 느려졌다(대신 처음 열기와 세로 스크롤이 훨씬 빨라졌다)
- 첫 에디터 탭은 WebView2 브라우저 프로세스를 띄우느라 0.6초쯤 걸린다
- Proxima Nova가 없는 PC에서는 Segoe UI로 보인다(글꼴 파일을 배포하려면 라이선스 확인이 필요)

## 진행 기록

- 2026-07-28: 이슈 분석 완료, `.gitignore`에 `CLAUDE.md` 추가
- 2026-07-28: **1번 완료** (`AppPaths` / `SafeFile` 신규, `App`·`TabManager`·`ResourceManager`·`MainWindow` 수정)
- 2026-07-28: **2번 완료** (필터 방식을 복제 → 제자리 `IsVisible` 토글로 전환. 5번 성능 개선의 절반이 여기서 같이 해결됨)
- 2026-07-28: **3번 완료** (단축키 중심 SP 작업, `TreeViewContextMenu` 중복 4벌 통합)
- 2026-07-28: **4번 완료** (체크박스/DEL 키 버그, Save 경로 O(N²) 제거)
- 2026-07-28: **5번 완료** (시작 시 조회 백그라운드화, 객체명 캐시, 참조 분석 재작성)
- 2026-10-08: **6번 완료** (전체 점검, 테스트 프로젝트 신설, Docker SQL Server로 통합/종단 검증)
- 2026-10-08: 6번 독립 리뷰 지적 12건 + 추가로 찾은 레이아웃/편집 창 문제 수정, 테스트 413 → 504개
- 2026-10-08: 2차 독립 리뷰 지적 10건 수정, 테스트 504 → 524개
- 2026-10-08: **7번 완료** (대용량 DB 성능: 트리 필터 수십 초 → 0.1초 등, Monaco 앱 포함, 기본 글꼴 Proxima Nova, UI/UX 정리), 테스트 524 → 555개

## 실제 DB에서 확인이 필요한 항목

1~5번 작업 때는 검증 PC에 SQL Server가 없어 아래를 확인하지 못했다. 6번 작업에서 Docker SQL Server 2022로 확인했다.

| 항목 | 상태 |
|---|---|
| `Ctrl+S` 저장 | 저장 경로(`TabManager.SaveEditorAsync`)를 실제 에디터+DB로 확인(`EditorTabTests`). WebView2 → WPF 키 이벤트 전달 자체는 수동 확인 필요 |
| `Ctrl+N` 새로 만들기 / `Ctrl+D` 복제 후 편집기 자동 열기 | 확인(`TreeOperationTests`) |
| 테이블 저장의 INSERT/UPDATE/DELETE 정확성 | `TableTransactionV2`를 `SaveTableChanges`로 다시 만들고 확인(`SqlManagerTableTests`, `EditorTabTests.TableTab_*`) |
| 참조 분석의 View / Function / Procedure 항목 | 확인(`TreeLoadingTests`, `SPReferenceAnalyzerTests`) |
| 테이블 편집 팝업의 체크박스 1회 클릭, 셀 편집 중 DEL 키 | 실제 마우스/키 입력이라 자동 테스트하지 못함 — 수동 확인 필요 |
| 에디터에서 `Alt+Break` / `Ctrl+Break` 취소 | 취소 동작(`CancelRun`)과 키 판정(`IsCancelKey`)은 테스트로 확인. WebView2가 이 키를 WPF로 넘기는지는 수동 확인 필요 |
