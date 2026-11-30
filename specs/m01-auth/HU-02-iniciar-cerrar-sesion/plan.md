# plan.md — HU-02 Iniciar y cerrar sesión (back)

1. **Componentes:** `Modules/Auth/LoginService.cs`, `SessionIssuer.cs`, `SessionController.cs`, los DTO `LoginRequest`, `RefreshRequest` y `LogoutRequest`, `PasswordHashing.VerifyAgainstDecoy` y `IUserRepository.UpdatePasswordHashAsync`.
2. **Decisiones:**
   - **Mismo error para correo inexistente y contraseña equivocada**, con un hash señuelo: no se pueden enumerar las cuentas de un campus.
   - **El estado se revela solo con la contraseña correcta:** quien conoce la contraseña es el dueño, y sin ese dato la app no podría llevarlo a verificar.
   - **Logout idempotente:** la app siempre limpia su sesión local, aunque el token ya no exista en el servidor.
   - **`SessionIssuer` compartido:** registro y login devuelven exactamente la misma forma (un solo fixture).
3. **Guardarraíles:** rate limit `auth`, refresh rotativo con detección de reutilización (02-03) y pruebas que comparan las dos respuestas de error.
4. **Validación:** IntegrationTest con `AuthApiFactory` (en memoria, reloj y correo controlados) + ContractTest + la batería de repositorios.
5. **Secuencia:** DTO → servicio → controller → filas de endpoints → pruebas → self-test.

## Ampliación SCRUM-131 (30-Nov-2026)

- **Componentes:** `LoginThrottle`, `TwoStepSettingsService`, `LoginOutcome`, `ConfirmTwoStepAsync`, DTO `TwoStepChallengeResponse`, `TwoStepLoginRequest`, `TwoStepStatus` y `ChangeTwoStepRequest`, `db/037-dos-pasos.js`.
- **Decisiones:**
  - **Bloqueo por correo y no por IP:** el campus sale por pocas IP y un atacante cambia de IP; el rate limit `auth` ya cubre la IP.
  - **El correo inexistente también se bloquea:** si no, el bloqueo diría qué cuentas existen.
  - **Código por correo y no TOTP:** reutiliza `VerificationCodes` de HU-03 y el correo institucional que todos tienen.
  - **202 sin sesión para el reto:** la app distingue el segundo paso sin un código de error y nunca recibe un token a medias.
  - **Cambiar el ajuste pide la contraseña:** una sesión robada no puede apagar el segundo factor.
- **Guardarraíles:** llave de Redis con SHA-256 del correo; el mismo `auth.invalid_code` para cualquier caso sin reto; el rate limit `auth` en las rutas nuevas.
- **Validación:** UnitTest con reloj y correo controlados, IntegrationTest de punta a punta, SecurityTest con `AuthRoutesApiFactory` (una IP distinta por petición para no chocar con el rate limit) y la batería de repositorios.
