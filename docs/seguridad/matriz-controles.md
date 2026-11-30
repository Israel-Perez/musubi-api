# Matriz de controles de seguridad

> SCRUM-131 (30-Nov-2026). Cada control dice dónde está y qué lo prueba. Referencias: OWASP ASVS 4.0.3 nivel 2, OWASP API Security Top 10 (2023) y OWASP MASVS 2 (la app). El detalle operativo vive en `AGENTS.md` §6 de cada repo; aquí solo se enlaza.

## 1. Autenticación y sesión (ASVS V2, V3 · API2)

| Control | Implementación | Evidencia |
|---|---|---|
| Contraseñas con hash adaptativo | PBKDF2-SHA512, 210 000 iteraciones; rehash al iniciar sesión si cambian los parámetros | `UnitTest/Auth/PasswordTests.cs` |
| Política de contraseña | 8 caracteres, una letra y un número (maqueta) | `auth.weak_password` en `RegistrationTests` |
| No revelar si una cuenta existe | Mismo error y mismo costo (contraseña señuelo) para un correo desconocido | `SessionFlowTests.Login_WrongPasswordAndUnknownEmail_LookExactlyTheSame`, `AuthRoutesSecurityTests` |
| Bloqueo por intentos (V2.2.1) | 5 contraseñas equivocadas por correo bloquean 15 minutos (`LoginThrottle`, Redis) | `UnitTest/Auth/LoginSecurityTests.cs`, `IntegrationTest/Auth/LoginSecurityFlowTests.cs`, `AuthRoutesSecurityTests.Login_FiveWrongPasswordsFromManyIps_*` |
| Segundo factor (V2.8) | Opcional: código de 6 dígitos al correo institucional (10 min, 5 intentos, un uso) | `LoginSecurityTests`, `LoginSecurityFlowTests`, `SecurityTest/Auth/TwoStepAuthTests.cs`; app `test/integration/two_step_flow_test.dart` |
| Tokens de sesión | JWT HS256 de 15 min + refresh token opaco rotativo (solo su hash en la base); reutilizar uno robado revoca la familia | `SessionTests`, `SecurityTest/Auth/JwtTests.cs` |
| Cierre de sesión real (V3.3) | Lista de revocación en Redis por `jti` y por persona | `TokenRevocationTests`, `TokenRevocationFlowTests` |
| Acciones sensibles con la contraseña | Eliminar la cuenta, cambiar la contraseña y la verificación en dos pasos | `AccountDeletionTests`, `PasswordChangeTests`, `TwoStepAuthTests` |

## 2. Autorización (ASVS V4 · API1, API3, API5)

| Control | Implementación | Evidencia |
|---|---|---|
| Sesión obligatoria por defecto | `FallbackPolicy`; `[AllowAnonymous]` explícito y revisado | `SecurityTest/Auth/ExplicitAuthTests.cs`, critic B3 |
| Nadie toca lo ajeno (BOLA) | Cada consulta filtra por dueño o participante; rutas "mías" sin id | `SecurityTest/*AuthTests.cs`; app `screen_security_flow_test.dart` |
| Rol de administrador | `[Authorize(Roles = "admin")]` y la base manda sobre el token | `AdminAuthTests` |
| Sin asignación masiva | DTOs de entrada cerrados | `Register_ExtraFields_CannotMakeAnAdminOrSkipVerification` |
| Cada fila del catálogo probada | Cobertura por endpoint en Integration y Security | `scripts/check_endpoint_tests.ps1` en el CI |

## 3. Entrada, salida y errores (ASVS V5, V7 · API8)

| Control | Implementación | Evidencia |
|---|---|---|
| Validación de entrada | DataAnnotations + reglas de dominio; 400 `validation.failed` | `ContractTest`, pruebas por módulo |
| Errores sin detalle interno | `problem+json` con `code` y `traceId` | `SecurityTest/Errors/ErrorContractTests.cs`, `ExceptionHandlingTests.cs` |
| Moderación de contenido | Léxico + Gemini en lo público, Rekognition en fotos | `docs/errores.md` (`moderation.*`) |
| Cabeceras de seguridad | HSTS 365 días, `nosniff`, sin `Server` | `SecurityTest/Hsts/HstsTests.cs`, `SecurityTest/Hosting/SecurityHeadersTests.cs`, CloudFront `SecurityHeadersPolicy` |

## 4. Datos y criptografía (ASVS V6, V8 · API3)

| Control | Implementación | Evidencia |
|---|---|---|
| CLABE cifrada | AES-256-GCM (`ClabeProtector`), llave en Parameter Store | `UnitTest/Orders/PayoutTests.cs` |
| Datos mínimos en respuestas | DTOs de salida; la CLABE completa solo a quien compra | `PaymentsAuthTests` |
| Secretos fuera del código | Parameter Store + user-secrets; gitleaks en el historial | job `gitleaks` |
| Sin datos personales en logs y fallos | Una línea por petición; `CrashScrubber` en la app | `Platform/Observability`, app `test/core/observability/crash_reporter_test.dart` |

## 5. Abuso y disponibilidad (API4, API6)

| Control | Implementación | Evidencia |
|---|---|---|
| Topes por persona, IP y ruta | 300/min con sesión, 600/min por IP, más `/auth`, fotos, chat, reportes e IA | `SecurityTest/Auth/RateLimitTests.cs` |
| TLS de punta a punta | CloudFront → balanceador por HTTPS (`origin.musubiapp.com.mx`, TLS 1.2/1.3, certificado ACM) y cabecera secreta | `infra/stack/compute.tf` (`aws_lb_listener.https`) |
| WAF en el borde | AWS WAF: tope por IP, reputación de IPs, reglas comunes de OWASP y entradas maliciosas | `infra/stack/waf.tf` |
| DDoS | AWS Shield Standard (CloudFront) + Auto Scaling 2→4 | `infra/stack/compute.tf` |
| Respaldos (RNF-16) | `mongodump` diario con restauración probada; S3 privado, cifrado y solo HTTPS, 30 días | `.github/workflows/backup-db.yml`, `infra/backups/main.tf` |

## 6. Cadena de suministro y DevSecOps

| Control | Implementación | Evidencia |
|---|---|---|
| SAST | Semgrep (`--config=auto` + reglas propias) | job `semgrep` |
| Calidad y seguridad del código | SonarCloud con cobertura (API: 4 suites; app: `flutter test --coverage`) | job `sonarcloud` de los dos repos |
| DAST | OWASP ZAP con y sin sesión | `dast.yml` |
| Dependencias | NuGetAudit, Trivy (SBOM CycloneDX), Dependabot con `cooldown` | `infra-up`, `release-play` |
| IaC | Trivy `config` sobre `infra/` | job `terraform` |
| Imagen | Multi-stage sin root, Trivy antes de publicar en ECR | `infra-up` |

## 7. App móvil (MASVS 2)

| Control | Implementación | Evidencia |
|---|---|---|
| MASVS-STORAGE | Tokens en `flutter_secure_storage`; `allowBackup=false`; la base local sin datos sensibles | `test/security/` |
| MASVS-NETWORK-1 | HTTPS fuera de desarrollo; release sin tráfico en claro | `android_config_test.dart` |
| MASVS-NETWORK-2 (pinning) | Solo confía en las raíces de Amazon Trust Services (el certificado de ACM), en Dio y en el WebSocket del chat | `amazon_trust_test.dart`, `test/integration/tls_pinning_test.dart` (un certificado de otra autoridad se rechaza) |
| MASVS-AUTH | Logout revoca el access token; dos pasos opcional | `session_security_test.dart`, `two_step_flow_test.dart` |
| MASVS-RESILIENCE | Código Dart ofuscado + R8; aviso si el teléfono tiene root | `release-play`, `root_warning_test.dart` |
| MASVS-PRIVACY | Aviso de privacidad, eliminación de cuenta, IA solo a petición | HU-46, HU-47 |

## 8. Riesgos aceptados de la infraestructura

SonarCloud y Trivy marcan estos puntos de `infra/`. Son decisiones de costo cero, y cada una tiene una mitigación. El análisis de SonarCloud los excluye por regla y archivo (`sonar.issue.ignore.multicriteria` del job `sonarcloud`), igual que los `#trivy:ignore` en el código:

| Hallazgo | Por qué se acepta | Mitigación |
|---|---|---|
| Instancias con IP pública (`terraform:S6329`, Trivy AWS-0104) | Un NAT Gateway cuesta ~32 USD al mes y Atlas y Redis Cloud no tienen IP fija | El grupo de seguridad solo acepta tráfico del balanceador (puerto 8080); no hay SSH abierto |
| Sin logs de acceso del ALB, CloudFront, el bucket de imágenes y el de respaldos (`terraform:S6258`, AWS-0053, AWS-0089) | Otro bucket y su almacenamiento | La API registra cada petición en CloudWatch (método, ruta, código, duración y `traceId`) y el WAF guarda métricas por regla |
| SNS sin llave KMS propia (`terraform:S6327`) | Las alarmas de CloudWatch no pueden publicar en un tema cifrado con la llave administrada de AWS; una propia cuesta ~1 USD al mes | El tema solo manda el nombre de la alarma a un correo del equipo; no lleva datos de personas |

## 9. Fuera de alcance (lo que un banco real además tendría)

- Certificación PCI-DSS: Musubi no procesa tarjetas (pago en efectivo o transferencia SPEI entre personas, D-01).
- Pentest externo y auditoría de terceros.
