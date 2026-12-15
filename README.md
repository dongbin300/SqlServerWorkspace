# SqlServerWorkspace
Microsoft SQL Server Management Tool

## 개발

```powershell
dotnet build SqlServerWorkspace.sln
dotnet run --project SqlServerWorkspace
dotnet test SqlServerWorkspace.Tests
```

- 테스트는 단위 / SQL Server 통합 / WPF UI·에디터(WebView2 + Monaco) 테스트로 나뉜다.
- SQL Server 통합 테스트는 환경 변수 `SSW_TEST_SQL`(master 접속 문자열)이 있을 때만 돈다. 테스트가 임시 DB(`ssw_t_*`)를 만들고 지우므로 운영 서버를 가리키지 않는다.

  ```powershell
  docker run -d --name ssw-test-sql -e ACCEPT_EULA=Y -e MSSQL_SA_PASSWORD=<비밀번호> -p 14333:1433 mcr.microsoft.com/mssql/server:2022-latest
  $env:SSW_TEST_SQL = "Server=localhost,14333;User Id=sa;Password=<비밀번호>;TrustServerCertificate=True"
  dotnet test SqlServerWorkspace.Tests --blame-hang-timeout 4m
  ```

- 에디터(Monaco 0.30.1)는 앱에 포함되어 있어 인터넷 없이 동작한다(`SqlServerWorkspace/Resources/monaco`, MIT 라이선스 — `LICENSE`, `ThirdPartyNotices.txt` 동봉).
- 기본 글꼴은 Proxima Nova다. 상용 글꼴이라 앱에 넣지 않았으므로 설치된 PC에서만 쓰이고, 없으면 Segoe UI(한글은 맑은 고딕)로 보인다.
- 대용량 DB 성능 측정: `SSW_TEST_SQL`과 함께 `SSW_PERF_DB`(측정할 DB 이름)를 주면 `LargeDatabaseBenchmark`가 돈다.

  ```powershell
  $env:SSW_PERF_DB = "SswBig"
  dotnet test SqlServerWorkspace.Tests --filter "FullyQualifiedName~LargeDatabaseBenchmark" --logger "console;verbosity=detailed"
  ```
- 환경 변수 `SSW_DATA_DIR`을 주면 앱이 그 폴더의 `connection.json`/`settings.json`을 쓴다(실제 연결 정보를 건드리지 않고 시험할 때).
