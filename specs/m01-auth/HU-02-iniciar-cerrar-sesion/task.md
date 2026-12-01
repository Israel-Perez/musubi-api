# HU-02 — Iniciar y cerrar sesión (tareas, back)

## T1 — Login, refresh y logout
- **Crear:** `Modules/Auth/LoginService.cs`, `SessionIssuer.cs` y `SessionController.cs`; los DTO de entrada; `UpdatePasswordHashAsync` en los dos repositorios.
- **Verificar:** `IntegrationTest/Auth/SessionFlowTests.cs`, `ContractTest/AuthContractTests.cs` y el self-test del estado pendiente.
- **Estado:** ✅ Hecho (21-Oct-2026).

## T2 — Bloqueo por intentos y verificación en dos pasos (SCRUM-131)
- **Crear:** `LoginThrottle.cs`, `TwoStepSettingsService.cs`; `LoginOutcome` y `ConfirmTwoStepAsync` en `LoginService`; `login/two-step` en `SessionController`; GET y PUT `two-step` en `AccountController`; `SetTwoStepAsync` en los dos repositorios; `db/037-dos-pasos.js`; `auth.login_locked` en `docs/errores.md`.
- **Verificar:** `UnitTest/Auth/LoginSecurityTests.cs`, `IntegrationTest/Auth/LoginSecurityFlowTests.cs`, `SecurityTest/Auth/TwoStepAuthTests.cs`, los dos casos de `SecurityTest/Auth/AuthRoutesSecurityTests.cs` y la batería de `TestShared/`.
- **Estado:** ✅ Hecho (30-Nov-2026; API `0.5.0-alpha.53`).

## T3 — Obligatoria para administradores (SCRUM-132)
- **Crear:** `TwoStepPolicy` (`Modules/Auth/StepUp.cs`) en `LoginService` y `TwoStepSettingsService`; `auth.two_step_required`; `AuthFlow.SessionAsync` para las pruebas de administración.
- **Verificar:** `LoginSecurityTests`, `LoginSecurityFlowTests` y las pruebas de `IntegrationTest/Admin/`.
- **Estado:** ✅ Hecho (01-Dic-2026; API `0.5.0-alpha.55`).

## Pendientes
- `NOTE (HU-40)`: suspender una cuenta (el login ya responde `auth.account_suspended` y el refresh corta la sesión).
