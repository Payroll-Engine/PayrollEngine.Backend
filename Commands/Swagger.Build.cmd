@echo off
setlocal

@echo Build swagger.json...
rem requires the dotnet tool swagger
rem dotnet tool install --version 10.2.3 Swashbuckle.AspNetCore.Cli
rem the host startup requires a connection string, no database access takes place
set PayrollDatabaseConnection=Server=localhost;Database=PayrollEngine;Integrated Security=false;
set PayrollServerConfiguration__DbCommandTimeout=00:02:00
set PayrollServerConfiguration__EnableSwagger=true
set PAYROLL_SWAGGER_GENERATION=true
rem show the configuration-dependent controllers: regulation shares and audit trails
set PayrollServerConfiguration__TenantIsolationLevel=Consolidation
set PayrollServerConfiguration__AuditTrail__Script=true
set PayrollServerConfiguration__AuditTrail__Lookup=true
set PayrollServerConfiguration__AuditTrail__Input=true
set PayrollServerConfiguration__AuditTrail__Payrun=true
set PayrollServerConfiguration__AuditTrail__Report=true
@echo.
pushd ..\Backend.Server
dotnet tool restore
dotnet swagger tofile --output ..\docs\swagger.json ..\Backend.Server\bin\Release\net10.0\PayrollEngine.Backend.Server.dll PayrollEngineBackendAPI
popd
endlocal
