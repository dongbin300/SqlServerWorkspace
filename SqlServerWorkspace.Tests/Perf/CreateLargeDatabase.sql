-- 성능 측정용 큰 DB(SswBig) 만들기: 테이블 20,000개(dbo + 스키마 mod01~mod12), 뷰 약 4,000개, 함수 6,000개, 프로시저 40,000개.
-- 테스트 서버(Docker 등)에서만 실행할 것. 같은 이름의 DB가 있으면 지우고 새로 만든다. 수십 분 걸린다.
--   sqlcmd -S localhost,14333 -U sa -P <비밀번호> -C -i CreateLargeDatabase.sql
-- 그 다음 SSW_PERF_DB=SswBig 으로 LargeDatabaseBenchmark를 돌린다(넓은 테이블 dbo.TB_WIDE는 벤치마크가 처음에 만든다).
SET NOCOUNT ON;
IF DB_ID('SswBig') IS NOT NULL BEGIN ALTER DATABASE SswBig SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE SswBig; END
GO
CREATE DATABASE SswBig
GO
ALTER DATABASE SswBig SET RECOVERY SIMPLE
GO
USE SswBig
GO
DECLARE @s INT = 1, @schemaSql NVARCHAR(200);
WHILE @s <= 12
BEGIN
	SET @schemaSql = N'CREATE SCHEMA [mod' + RIGHT('00' + CAST(@s AS VARCHAR(2)), 2) + N']';
	EXEC(@schemaSql);
	SET @s += 1;
END
GO
-- 20,000 tables (dbo 60%, 12 module schemas 40%), 8~24 columns each
DECLARE @i INT = 1, @sql NVARCHAR(MAX), @cols NVARCHAR(MAX), @c INT, @n INT, @schema SYSNAME;
WHILE @i <= 20000
BEGIN
	SET @schema = CASE WHEN @i % 5 IN (0, 1) THEN N'mod' + RIGHT('00' + CAST(@i % 12 + 1 AS VARCHAR(2)), 2) ELSE N'dbo' END;
	SET @n = 8 + (@i % 17);
	SET @cols = N'id INT NOT NULL PRIMARY KEY';
	SET @c = 1;
	WHILE @c <= @n
	BEGIN
		SET @cols += N', col_' + CAST(@c AS NVARCHAR(10)) + CASE @c % 4 WHEN 0 THEN N' NVARCHAR(100) NULL' WHEN 1 THEN N' INT NULL' WHEN 2 THEN N' DATETIME2(3) NULL' ELSE N' DECIMAL(18,2) NULL' END;
		SET @c += 1;
	END
	SET @sql = N'CREATE TABLE ' + QUOTENAME(@schema) + N'.' + QUOTENAME(N'TB_' + CASE @i % 7 WHEN 0 THEN N'ORDER_' WHEN 1 THEN N'CUST_' WHEN 2 THEN N'ITEM_' WHEN 3 THEN N'LOG_' WHEN 4 THEN N'HIST_' WHEN 5 THEN N'CODE_' ELSE N'TEMP_' END + RIGHT('00000' + CAST(@i AS VARCHAR(6)), 5)) + N' (' + @cols + N')';
	BEGIN TRY EXEC(@sql); END TRY BEGIN CATCH PRINT ERROR_MESSAGE(); END CATCH
	SET @i += 1;
END
GO
-- 6,000 views
DECLARE @i INT = 1, @sql NVARCHAR(MAX), @schema SYSNAME;
WHILE @i <= 6000
BEGIN
	SET @schema = CASE WHEN @i % 5 = 0 THEN N'mod' + RIGHT('00' + CAST(@i % 12 + 1 AS VARCHAR(2)), 2) ELSE N'dbo' END;
	SET @sql = N'CREATE VIEW ' + QUOTENAME(@schema) + N'.' + QUOTENAME(N'VW_REPORT_' + RIGHT('00000' + CAST(@i AS VARCHAR(6)), 5)) + N' AS SELECT id, col_1 FROM dbo.' + QUOTENAME(N'TB_' + CASE (@i * 5 + 2) % 7 WHEN 0 THEN N'ORDER_' WHEN 1 THEN N'CUST_' WHEN 2 THEN N'ITEM_' WHEN 3 THEN N'LOG_' WHEN 4 THEN N'HIST_' WHEN 5 THEN N'CODE_' ELSE N'TEMP_' END + RIGHT('00000' + CAST(@i * 5 + 2 AS VARCHAR(6)), 5));
	BEGIN TRY EXEC(@sql); END TRY BEGIN CATCH END CATCH
	SET @i += 1;
END
GO
-- 6,000 scalar functions
DECLARE @i INT = 1, @sql NVARCHAR(MAX);
WHILE @i <= 6000
BEGIN
	SET @sql = N'CREATE FUNCTION dbo.' + QUOTENAME(N'FN_CALC_' + RIGHT('00000' + CAST(@i AS VARCHAR(6)), 5)) + N' (@a INT) RETURNS INT AS BEGIN RETURN @a * ' + CAST(@i AS NVARCHAR(10)) + N' END';
	BEGIN TRY EXEC(@sql); END TRY BEGIN CATCH PRINT ERROR_MESSAGE(); END CATCH
	SET @i += 1;
END
GO
-- 40,000 procedures (dbo 75%), bodies reference a few tables
DECLARE @i INT = 1, @sql NVARCHAR(MAX), @schema SYSNAME, @t1 SYSNAME, @t2 SYSNAME, @body NVARCHAR(MAX), @k INT;
WHILE @i <= 40000
BEGIN
	SET @schema = CASE WHEN @i % 4 = 0 THEN N'mod' + RIGHT('00' + CAST(@i % 12 + 1 AS VARCHAR(2)), 2) ELSE N'dbo' END;
	SET @t1 = N'TB_' + CASE (@i * 3 + 2) % 7 WHEN 0 THEN N'ORDER_' WHEN 1 THEN N'CUST_' WHEN 2 THEN N'ITEM_' WHEN 3 THEN N'LOG_' WHEN 4 THEN N'HIST_' WHEN 5 THEN N'CODE_' ELSE N'TEMP_' END + RIGHT('00000' + CAST((@i * 3 + 2) % 20000 + 1 AS VARCHAR(6)), 5);
	SET @t2 = N'TB_' + CASE (@i * 7 + 3) % 7 WHEN 0 THEN N'ORDER_' WHEN 1 THEN N'CUST_' WHEN 2 THEN N'ITEM_' WHEN 3 THEN N'LOG_' WHEN 4 THEN N'HIST_' WHEN 5 THEN N'CODE_' ELSE N'TEMP_' END + RIGHT('00000' + CAST((@i * 7 + 3) % 20000 + 1 AS VARCHAR(6)), 5);
	SET @body = N'
	SET NOCOUNT ON;
	-- 업무 처리 ' + CAST(@i AS NVARCHAR(10)) + N'
	DECLARE @cnt INT = 0;
	SELECT @cnt = COUNT(*) FROM ' + @t1 + N' WHERE id > @id;
	IF @cnt > 0
	BEGIN
		SELECT TOP (100) * FROM ' + @t2 + N' ORDER BY id DESC;
	END';
	SET @k = 0;
	WHILE @k < (@i % 6)
	BEGIN
		SET @body += N'
	-- 반복 블록 ' + CAST(@k AS NVARCHAR(10)) + N'
	IF EXISTS (SELECT 1 FROM ' + @t1 + N' WHERE id = @id + ' + CAST(@k AS NVARCHAR(10)) + N') SELECT ' + CAST(@k AS NVARCHAR(10)) + N' AS step;';
		SET @k += 1;
	END
	SET @sql = N'CREATE PROCEDURE ' + QUOTENAME(@schema) + N'.' + QUOTENAME(N'USP_' + CASE @i % 6 WHEN 0 THEN N'GET_' WHEN 1 THEN N'SET_' WHEN 2 THEN N'BATCH_' WHEN 3 THEN N'RPT_' WHEN 4 THEN N'IF_' ELSE N'SYNC_' END + RIGHT('00000' + CAST(@i AS VARCHAR(6)), 5)) + N' @id INT = 0 AS
BEGIN' + @body + N'
END';
	BEGIN TRY EXEC(@sql); END TRY BEGIN CATCH PRINT ERROR_MESSAGE(); END CATCH
	SET @i += 1;
END
GO
SELECT type_desc, COUNT(*) AS cnt FROM sys.objects WHERE is_ms_shipped = 0 GROUP BY type_desc ORDER BY cnt DESC;
GO
