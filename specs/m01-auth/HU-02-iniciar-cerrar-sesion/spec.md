# HU-02 — Iniciar y cerrar sesión

**HU / Jira / Sprint / Módulo / Contraparte:** HU-02 / SCRUM-20 (ampliación: SCRUM-131) / S2 / M-01 / [musubi-app:HU-02](https://github.com/Israel-Perez/musubi-app/tree/main/specs/m01-auth/HU-02-iniciar-cerrar-sesion)

## Contexto
El estudiante entra con su correo institucional y su contraseña (maqueta `Iniciar sesion`) y sale desde Perfil. La sesión no caduca mientras use la app (L-16g): el access token dura 15 min y se renueva con el refresh token rotativo de `02-03`. **Depende de**: `02-03`, `HU-01` y `HU-03`.

## Requisitos
1. **Login:** correo (sin distinguir mayúsculas) y contraseña. La respuesta es la misma `SessionResponse` que la de `verification/confirm`.
2. **Sin enumeración (OWASP API2):** un correo inexistente y una contraseña equivocada responden lo mismo (`auth.invalid_credentials`, 401). Si el correo no existe, se verifica igual contra un hash señuelo para que el tiempo de respuesta no lo delate.
3. **Estado de la cuenta:** solo **después** de una contraseña correcta se dice por qué no puede entrar: `auth.email_not_verified` (pendiente, la app lo lleva a verificar) o `auth.account_suspended` (HU-40).
4. **Rehash:** si el hash guardado usa parámetros viejos, se recalcula al entrar.
5. **Renovar:** `refresh` rota el token en cada uso. Si se reutiliza un token ya rotado, se revoca toda la familia (posible robo). Un token vencido, revocado o desconocido, o una cuenta borrada o suspendida, responde `auth.session_expired`.
6. **Cerrar sesión (L-10):** revoca solo la sesión de ese dispositivo. Es idempotente: un token desconocido también responde 204.
7. Los tres endpoints son públicos (aún no hay un access token válido) y llevan el rate limit `auth` por IP.

## Diseño
- `LoginService` (`LoginAsync`, `RefreshAsync`, `LogoutAsync`) y `SessionController`.
- `SessionIssuer` arma la `SessionResponse` (access JWT + refresh token + usuario con campus) y la comparten registro y login.
- `PasswordHashing.VerifyAgainstDecoy` cubre el correo inexistente.
- `IUserRepository.UpdatePasswordHashAsync` (Mongo + InMemory, misma batería de `TestShared/`) para el rehash.
- S6960 obligó a separar los controllers por responsabilidad: `AuthController` (registro), `SessionController` (sesión) y `PasswordController` (HU-56). El helper `this.Respond(result, status)` vive en `Platform/Errors/ApiProblemExtensions.cs`.

## Contratos
- Filas en [`docs/endpoints.md`](../../../docs/endpoints.md): `POST /api/v1/auth/login`, `POST /api/v1/auth/refresh` y `POST /api/v1/auth/logout`.
- Fixture: `ContractTest/Fixtures/session.json` (login y refresh tienen la misma forma que la confirmación).
- Errores: `auth.invalid_credentials`, `auth.email_not_verified`, `auth.account_suspended` y `auth.session_expired` en [`docs/errores.md`](../../../docs/errores.md).

## Tests
- `IntegrationTest/Auth/SessionFlowTests.cs` (9):
  - login de una cuenta activa (correo en mayúsculas, `sub` del JWT = id del usuario);
  - contraseña equivocada igual a correo inexistente;
  - cuenta pendiente: `email_not_verified` solo con la contraseña correcta;
  - cuenta suspendida;
  - falta la contraseña → `validation.failed`;
  - refresh rota el token y la reutilización revoca la familia;
  - token desconocido;
  - cuenta borrada después del login;
  - el logout cierra solo ese dispositivo y es idempotente.
- `ContractTest/AuthContractTests.cs`: `LoginAndRefresh_ReturnTheSameSessionShape`.
- `TestShared/Auth/AuthRepositoryContract.cs`: `Users_UpdatePasswordHash_ReplacesOnlyTheHash` (InMemory en UnitTest; Mongo en DatabaseTest).
- `SecurityTest/Auth/ExplicitAuthTests.cs` ya cubre los controllers nuevos (auth explícita).
- Self-test (21-Oct-2026): si `email_not_verified` se revela con la contraseña equivocada, falla `Login_PendingUser_IsAskedToVerifyOnlyWithTheRightPassword`.

## Criterios
- Build Release 0/0 · Unit 91/91 · Integration 46/46 · Security 28/28 · Contract 5/5.
- `check_endpoints`: 12 rutas con fila · critic PASS · Semgrep 0 hallazgos.

## Límites
- El señuelo iguala el costo del hash, no cada microsegundo (la búsqueda en la base sigue ahí). El rate limit por IP acota la medición.
- Ver y cerrar las sesiones de otros dispositivos no entra en esta HU.

## Ampliación SCRUM-131: bloqueo por intentos y verificación en dos pasos (30-Nov-2026)

### Contexto
La auditoría v2 pregunta si la seguridad está al nivel de una fintech. Se agregan dos controles al inicio de sesión: OWASP ASVS V2.2.1 (bloqueo por intentos) y V2.8 (segundo factor).

### Requisitos
8. **Bloqueo por intentos:**
   - tras 5 contraseñas equivocadas para un mismo correo, ese correo no puede iniciar sesión durante 15 minutos, aunque después llegue la contraseña correcta: `auth.login_locked` (429);
   - cuenta igual para un correo que no existe, así el bloqueo no revela qué cuentas hay;
   - la contraseña correcta borra los fallos anteriores y recuperar la contraseña (HU-56) quita el bloqueo;
   - la llave en Redis es el SHA-256 del correo, nunca el correo.
9. **Verificación en dos pasos (opcional por cuenta):**
   - si la cuenta la tiene encendida, la contraseña correcta responde **202** con `TwoStepChallengeResponse { required, email, resendAvailableAt }` y manda un código de 6 dígitos al correo (propósito `loginTwoStep`); no hay sesión todavía;
   - volver a escribir la contraseña dentro de 60 s no manda otro código;
   - una contraseña equivocada no manda nada;
   - `POST /auth/login/two-step` con el correo y el código abre la sesión (la misma `SessionResponse`). El código vence en 10 minutos y se quema con 5 intentos equivocados (`auth.code_attempts_exceeded`);
   - sin un inicio pendiente, con un correo inexistente o con la función apagada responde igual: `auth.invalid_code`; un correo bloqueado responde `auth.login_locked`.
10. **Encenderla o apagarla:**
    - `GET /account/two-step` da el estado de la cuenta del token;
    - `PUT /account/two-step` lo cambia y pide la contraseña actual (una sesión robada no puede apagarla);
    - no hay ruta con id: solo la cuenta propia;
    - con una cuenta borrada, la sesión termina.

11. **Administradores (SCRUM-132, 01-Dic-2026):** una cuenta con el rol `admin` o con el correo en `Admin:Emails` siempre recibe el reto (202), aunque no la haya encendido; `GET /account/two-step` la muestra encendida y apagarla responde 409 `auth.two_step_required`. Modera las cuentas y publicaciones del campus: una contraseña filtrada no debe bastar.

### Diseño
- `Modules/Auth/StepUp.cs` (`TwoStepPolicy`, SCRUM-132): decide si el login pide el código (encendida u obligatoria).
- `Modules/Auth/LoginThrottle.cs` (`MaxFailures` = 5, `LockTime` = 15 min).
- `LoginService.LoginAsync` devuelve `LoginOutcome(Session, Challenge)` y `ConfirmTwoStepAsync`; `TwoStepSettingsService`.
- `SessionController`: 202 para el reto y `login/two-step`. `AccountController`: GET y PUT `two-step`.
- `users.twoStepEnabled` (`db/037-dos-pasos.js`, esquema 37) e `IUserRepository.SetTwoStepAsync` (Mongo e InMemory).
- Reutiliza los códigos de `VerificationCodes` (HU-03): 6 dígitos, 10 minutos de vida, 60 s entre envíos y 5 intentos.

### Contratos
- Filas en [`docs/endpoints.md`](../../../docs/endpoints.md):
  - `POST /api/v1/auth/login` (cambia: 202 con el reto y 429 con el bloqueo);
  - `POST /api/v1/auth/login/two-step`;
  - `GET /api/v1/account/two-step` y `PUT /api/v1/account/two-step`.
- Errores en [`docs/errores.md`](../../../docs/errores.md): `auth.login_locked` (nuevo); se reutilizan `auth.invalid_code` y `auth.code_attempts_exceeded` (HU-03).

### Tests
- `UnitTest/Auth/LoginSecurityTests.cs` (12):
  - bloqueo: 5 fallos bloquean aunque llegue la contraseña correcta; un correo inexistente se bloquea igual; la contraseña correcta borra los fallos; recuperar la contraseña lo quita; la llave es un hash;
  - dos pasos: la contraseña solo manda el código y el código abre la sesión; no reenvía antes de un minuto; una contraseña equivocada no manda nada; 5 códigos equivocados lo queman; sin inicio pendiente es código inválido;
  - ajustes: piden la contraseña y encienden y apagan; una cuenta borrada termina la sesión.
- `IntegrationTest/Auth/LoginSecurityFlowTests.cs` (4): bloqueo y desbloqueo al recuperar la contraseña, correo inexistente, encender → entrar con el código → apagar, y confirmar sin inicio pendiente.
- SCRUM-132: `LoginSecurityTests` (`AnAdmin_AlwaysGetsTheCode_EvenWithoutTurningItOn`, `AnEmailInAdminEmails_AlsoGetsTheCode_BeforeHavingTheRole`, `AnAdmin_SeesItOn_AndCannotTurnItOff`) y `LoginSecurityFlowTests.AnAdmin_AlwaysNeedsTheCode_AndCannotTurnItOff`; las pruebas de administración inician sesión con el código (`AuthFlow.SessionAsync`).
- `SecurityTest/Auth/TwoStepAuthTests.cs` (3): sin sesión es 401; solo la cuenta del token y sin ruta con id; sin contraseña o sin estado es error de validación.
- `SecurityTest/Auth/AuthRoutesSecurityTests.cs`:
  - `Login_FiveWrongPasswordsFromManyIps_LockTheEmail_AndLookTheSameForAnUnknownEmail`: el bloqueo es por correo, no por IP;
  - `TwoStepConfirm_LooksTheSameForAnAccountAndAnUnknownEmail_AndNeverGivesASession`: no enumera cuentas e ignora campos extra.
- `TestShared/Auth/AuthRepositoryContract.cs`: `Users_SetTwoStep_TurnsItOnAndOff_AndOtherChangesKeepIt` (InMemory en UnitTest; Mongo en DatabaseTest).

### Criterios
- Suites completas en verde (30-Nov-2026, `e7bf137`): Unit 1147 (1 omitida: Gemini real) · Integration 235 · Security 376 · Contract 33.
- `check_endpoints` 135 rutas con fila · `check_endpoint_tests` OK en las tres suites · critic PASS.
- En producción desde la API `0.5.0-alpha.53` (esquema 37).

### Límites
- El código va al correo institucional, no a una app de autenticación (TOTP): no hay otro canal confiable para todo el campus sin costo.
- La verificación en dos pasos es opcional para estudiantes (obligatoria solo para administradores desde SCRUM-132); volverla obligatoria para todos es decisión de producto.
- El bloqueo vive en Redis: si Redis no responde, el login sigue con el rate limit `auth` por IP (degradación, RNF-15).

## Aprobación y Control de Cambios
- **Estado:** 🚧 Borrador con evidencia
- **Revisores:** Pendiente de designar (1 integrante distinto del autor)
- **Fecha:** 21-Oct-2026
- **Detalle:** Sprint movido de S1 a S2 (sprint activo en Jira).
- **30-Nov-2026 (SCRUM-131):** ampliación con el bloqueo por intentos y la verificación en dos pasos (requisitos 8 a 10 y sus rutas). La sección se escribió después de implementarlas, cuando la auditoría encontró que las filas de `docs/endpoints.md` citaban esta spec sin que la describiera.
