# musubi-api

API de **MUSUBI**, la app de compra-venta entre estudiantes de la UTTT. Hecha con **ASP.NET Core / .NET 10**, **MongoDB Atlas** y **Redis**, desplegada en **AWS** y versionada en `api/v1`.

Se desarrolla con **Spec Driven Development (SDD)** y DevSecOps:

- Cada cambio nace de una spec en `specs/` (plantilla `specs/_template.md`) y se verifica con pruebas y guardarraíles en el CI.
- Las reglas no negociables están en `.specify/memory/constitution.md`.

**Enlaces:**

| Qué | Dónde |
|---|---|
| API en producción | <https://api.musubiapp.com.mx> (`GET /api/v1/ping`) |
| App Flutter (repo hermano) | <https://github.com/Israel-Perez/musubi-app> |
| Contrato entre repos (135 endpoints) | [`docs/endpoints.md`](docs/endpoints.md) |
| Historias de usuario ↔ specs ↔ pruebas | [`docs/trazabilidad.md`](docs/trazabilidad.md) |
| Versiones de la API, la app y la infraestructura | [`docs/versionado.md`](docs/versionado.md) |
| Matriz de controles de seguridad (ASVS L2, API Top 10, MASVS) | [`docs/seguridad/matriz-controles.md`](docs/seguridad/matriz-controles.md) |
| Lineamientos de la materia (evaluación 02-Dic-2026) | [`docs/bitacora/lineamientos-materia.md`](docs/bitacora/lineamientos-materia.md) |
| Backlog y documentación funcional | Jira (proyecto `SCRUM`) y Confluence |

## Qué hace

Es un monolito modular, una sola API REST con **14 módulos** (`Musubi.Api/Modules/`, detalle en [`docs/modulos.md`](docs/modulos.md)):

| Módulo | Qué cubre |
|---|---|
| Auth | Registro con correo institucional y código, sesión con JWT + refresh rotativo, logout, verificación en dos pasos por correo (obligatoria para administradores), bloqueo por intentos, recuperar y cambiar la contraseña, eliminar la cuenta |
| Profiles | Perfil, privacidad, intereses, insignias de confianza |
| Listings | Publicar con fotos, editar, pausar, piezas, búsqueda con filtros, vitrina, populares, favoritos, búsquedas guardadas, comparar y "Avísame" |
| PurchaseRequests y Matching | "Se busca", ofertas, coincidencias automáticas |
| Chat | Chat en tiempo real (SignalR), con fotos moderadas, "escribiendo…" y "leído" |
| Orders | Pedidos, pago en efectivo con código o por transferencia (CLABE cifrada; cambiarla pide la contraseña), apartar 24 h con QR, recordatorio de la entrega y "Ya llegué" |
| Reputation | Calificaciones, reportes y bloqueos |
| Notifications | Centro de avisos y push con Firebase |
| GenAi | Acuerdo de entrega e ideas de publicación con Gemini |
| Recommendations | "Recomendado para ti" y precio sugerido con ML.NET (regresión por campus, medida con MAE) |
| SellerSupport | Apoyo a vendedores |
| Admin | Moderación de reportes y cuentas, categorías |

Además, todo texto o foto que publica una persona pasa por moderación antes de guardarse: las fotos con AWS Rekognition; el texto público con un léxico propio y Gemini; el chat y lo privado solo con el léxico (nunca sale a Gemini).

## Arquitectura

```
App Flutter ──HTTPS (pinning)──▶ AWS WAF + CloudFront (api.musubiapp.com.mx, ACM, TLS 1.2+)
                                   ├─ /media/*  ──▶ S3 privado (CDN de imágenes, OAC)
                                   └─ /api, /hubs ──HTTPS──▶ ALB (solo 443, TLS 1.2/1.3) ──▶ Auto Scaling Group:
                                                              2 a 4 EC2 t3.micro en 2 zonas (Docker, imagen de ECR)
                                                                ├─▶ MongoDB Atlas M0 (base NoSQL de documentos)
                                                                ├─▶ Redis Cloud (caché, revocación de JWT, bloqueo, SignalR)
                                                                ├─▶ SES · Rekognition · FCM · Gemini
                                                                └─▶ colector ADOT ──▶ AWS X-Ray (trazas)
```

- **IaC:** Terraform en [`infra/`](infra/README.md), en tres raíces: `stack` (lo crean y destruyen `infra-up` e `infra-down`), `bootstrap` y `backups` (el bucket de respaldos, que `infra-down` no borra).
- **Secretos:** en Parameter Store (`/musubi/prod/*`, cifrados con KMS), nunca en el repo.
- **Base de datos:** 37 scripts `mongosh` numerados e idempotentes en [`db/`](db/). Tienen 89 índices (únicos, parciales y TTL) y validación de esquema; el modelo está en [`docs/modelo-datos.md`](docs/modelo-datos.md).
- **Respaldos:** `backup-db` hace un `mongodump` diario, prueba la restauración en un MongoDB temporal y guarda la copia cifrada 30 días en S3. Cómo restaurar: [`db/README.md`](db/README.md).

## Seguridad (DevSecOps)

Cumple OWASP ASVS 4.0.3 nivel 2 y el API Security Top 10. Cada control tiene su evidencia en la [matriz de controles](docs/seguridad/matriz-controles.md), que incluye la sección "Nivel fintech".

- **Sesión:** JWT HS256 de 15 min y refresh token rotativo con detección de reutilización.
  - El access token se revoca de inmediato con una lista en Redis: logout, suspensión, cambio de contraseña o cuenta eliminada.
  - Contraseñas con PBKDF2-SHA512 de 210 000 iteraciones.
- **Inicio de sesión:**
  - verificación en dos pasos con un código al correo: opcional para estudiantes y obligatoria para administradores;
  - 5 contraseñas equivocadas bloquean el correo 15 minutos, sin revelar si la cuenta existe.
- **Re-autenticación:** eliminar la cuenta, cambiar la contraseña, la verificación en dos pasos y la CLABE donde se reciben los pagos piden la contraseña actual.
- **Por defecto, todo pide sesión:** la autenticación es explícita en cada controller y se verifica con una prueba.
- **Rate limit:** 300 peticiones por minuto por persona y 600 por IP, más topes propios en `/auth`, subidas, chat, reportes e IA.
- **Borde:** AWS WAF (reglas de OWASP, reputación de IPs y tope por IP) y Shield Standard en CloudFront.
- **Errores:** `problem+json` sin detalle interno, con `traceId`.
- **Transporte:** TLS de punta a punta (CloudFront y el balanceador solo por HTTPS), HSTS de 1 año y CORS restringido; el balanceador solo acepta a CloudFront.
- **Encabezados:** `nosniff`, `Cross-Origin-Resource-Policy` y `Referrer-Policy` en cada respuesta, sin `Server`.
- **Datos sensibles:** la CLABE se cifra con AES-256-GCM y solo se muestra enmascarada. Hay moderación de contenido y validación de entradas.
- **Contenedor:** multi-stage, sin usuario root.
- **CI y CD:** detalle en las tablas de abajo.

## Rendimiento

| Técnica | Dónde |
|---|---|
| Caché | En 3 niveles: datos en Redis (cache-aside), caché de salida de las listas públicas, y ETag/304 junto con la caché de la app |
| Rate limiting | Global por persona e IP, más `/auth`, subidas, chat, reportes e IA |
| Middleware | Encabezados de CloudFront, registro por petición, errores, compresión |
| Paginación | Por cursor |
| Índices | 89, en `db/` |
| Serialización | JSON camelCase |
| Compresión | Brotli y Gzip (nivel medido; nunca en `/auth`) |

## Observabilidad

- **Logs:** JSON fuera de Development, una línea por petición, en CloudWatch (`/musubi/prod/api`).
- **Alarmas con aviso por correo (SNS):**
  - errores de la API;
  - 5xx del balanceador;
  - instancias sanas;
  - latencia p95.
- **Dashboard:** `musubi-api`.
- **Trazas:** OpenTelemetry en la API (10 % de las peticiones) hacia AWS X-Ray por el colector ADOT de cada instancia. El `traceId` de un error se busca en X-Ray con `annotation[musubi.request_id] = "<traceId>"`.
- Todo definido en [`infra/stack/observability.tf`](infra/stack/observability.tf) y [`infra/stack/user-data.sh.tftpl`](infra/stack/user-data.sh.tftpl).

## Pruebas

Conteos al 01-Dic-2026 (API `0.5.0-alpha.55`), todos en verde:

| Suite | Pruebas | Qué cubre |
|---|---|---|
| `UnitTest` | 1154 (1 omitida: la evaluación contra Gemini real, que necesita la llave) | Reglas de los servicios, validadores, configuración |
| `IntegrationTest` | 237 | Flujos HTTP completos (WebApplicationFactory) |
| `SecurityTest` | 378 | 401/403, BOLA, JWT, bloqueo, dos pasos, re-autenticación, rate limit, CORS, HSTS, encabezados de seguridad, errores, compresión |
| `ContractTest` | 33 | La forma JSON que consume la app |
| `DatabaseTest` | 215 | Índices, esquema y repositorios contra MongoDB real (Testcontainers) |
| `PerformanceTest` | 4 | p95 bajo carga concurrente |
| `MutationTest` | semanal | Stryker.NET (workflow `mutation.yml`) |

Cada fila de `docs/endpoints.md` tiene prueba unitaria, de integración y de seguridad. Lo exige `scripts/check_endpoint_tests.ps1` en el CI, así que un endpoint nuevo sin sus pruebas no entra.

## CI y CD

| Job (`ci-pr.yml`, en cada PR y push a `main`) | Qué hace |
|---|---|
| `build` | Build Release sin errores ni advertencias (analizadores como error) |
| `unit`, `integration`, `security` | Suites y el guard de pruebas por endpoint |
| `contract`, `database`, `performance` | Suites |
| `critic` | Guardarraíles: sin secretos, sin `TODO`, auth explícita, sin `catch` en controllers |
| `endpoints` | El catálogo y el código coinciden |
| `semgrep` | SAST (`--config=auto` + reglas propias) |
| `docker-build` | Imagen y escaneo con **Trivy** |
| `gitleaks` | Secretos en el historial completo de Git |
| `dast` (`dast.yml`) | **DAST con OWASP ZAP**: escanea la API levantada en el job (modo Production, con y sin sesión) en cada PR, al fusionar y cada semana. Falla con riesgo Alto |
| `terraform` | `fmt`, `validate` y escaneo de seguridad del IaC con **Trivy** (falla con HIGH o CRITICAL) |
| `sonarcloud` | **SonarCloud** con la cobertura de 4 suites (proyecto `Israel-Perez_musubi-api`) |

| CD | Qué hace |
|---|---|
| `infra-up` | OIDC hacia AWS sin llaves, imagen con **SBOM (CycloneDX)** y compuerta de **Trivy** antes de publicarla en ECR (escaneo al subir, tags inmutables), scripts de la base, `terraform apply`, reemplazo de instancias, prueba de humo y tag `api-vX.Y.Z` |
| `infra-down` | Destruye la infraestructura (costo cero fuera de uso); los respaldos se quedan |
| `backup-db` | Diario: `mongodump`, prueba de restauración y copia cifrada en S3 (30 días) |

Las actions están fijadas por SHA y Dependabot mantiene al día NuGet, actions y Docker.

## Puesta en marcha

```powershell
dotnet restore Musubi.slnx
dotnet run --project Musubi.Api          # Development: en memoria (sin MongoDB), http://localhost:5080
# /api/v1/ping  ·  /health  ·  /health/ready  ·  /scalar (referencia interactiva, solo Development)
```

- **MongoDB local o Atlas:** ver [`deploy/README.md`](deploy/README.md).
- **Llave JWT fija:** `dotnet user-secrets --project Musubi.Api set "Jwt:SigningKey" "<base64 de 32+ bytes>"`. Fuera de Development la API no arranca sin ella.
- **Secretos:** solo en user-secrets o en Parameter Store. La tabla de claves está en [`01-04`](specs/phase-01-foundation/01-04-config-reference/spec.md).

**Comandos de calidad (los mismos del CI):**

```powershell
dotnet build Musubi.slnx -c Release
dotnet test --project UnitTest/UnitTest.csproj -c Release --no-build   # igual: IntegrationTest, SecurityTest, ContractTest
pwsh scripts/check_endpoint_tests.ps1 -Suite UnitTest                   # e IntegrationTest / SecurityTest después de su suite
pwsh scripts/critic-guardrails.ps1
pwsh scripts/check_endpoints.ps1
semgrep scan --config=auto --config=.semgrep/semgrep.yaml --error
```

## Estructura

```
Musubi.Api/        Program.cs, Platform/ (auth, caché, hosting, datos, medios, moderación, tiempo real), Modules/ (14)
UnitTest/ IntegrationTest/ SecurityTest/ ContractTest/ DatabaseTest/ PerformanceTest/ MutationTest/ TestShared/
db/                scripts mongosh numerados e idempotentes
infra/             Terraform (bootstrap, stack y backups)
specs/             SDD: fases 00–02 y mNN-<modulo>/HU-NN-*/
docs/              endpoints, modelo de datos, trazabilidad, módulos, errores, versionado, seguridad/, MCP, guía del equipo
scripts/           critic, endpoints, pruebas por endpoint, secciones compartidas
.claude/ .opencode/  agentes de IA (3) y skills (10)
```

## IA en el desarrollo

- **Agentes:** 3 sub-agentes en `.claude/agents/`.
  - `slice-scaffolder`: arma el esqueleto de una HU.
  - `security-reviewer`: revisa contra OWASP antes de cada push. Es de solo lectura.
  - `traceability-clerk`: cuida spec ↔ código ↔ prueba ↔ Jira. Es de solo lectura.
- **Skills:** 10 en `.claude/skills/`.
- **MCP:** Atlassian (Jira y Confluence) y AWS ([`docs/mcp.md`](docs/mcp.md)).
- **Memoria:** el aprendizaje del desarrollo queda en [`Memoria.md`](Memoria.md); las reglas permanentes, en `AGENTS.md`.

## Flujo SDD y ramas

¿Eres nuevo en el equipo? Lee [`docs/guia-equipo.md`](docs/guia-equipo.md).

1. Spec de la HU (`specs/mNN-<modulo>/HU-NN-<slug>/`).
2. Rama `feature/SCRUM-NN-slug`.
3. Implementación y pruebas.
4. `security-reviewer`.
5. PR con la clave Jira y el checklist.

`main` está protegida (ruleset "Main Proteccion", spec [`02-08`](specs/phase-02-architecture/02-08-ci-cd/spec.md)): no acepta force push, exige PR con 1 aprobación y los checks del CI en verde con la rama al día (incluidos `gitleaks` y `zap`).

## Créditos

Las prácticas de SDD, DevSecOps y guardarraíles se adaptaron del repositorio de referencia **WebAPIDevSecOpsScallingSDD**, compartido en la materia de Aplicaciones Móviles. Se copió la forma de trabajar, no el dominio ni el stack.
