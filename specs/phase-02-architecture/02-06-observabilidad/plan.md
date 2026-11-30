# plan.md — 02-06 Observabilidad y seguridad en el pipeline (borrador)

Se completa **al iniciar la spec** (skill `spec-first-writing`):

1. **Componentes:** carpetas de `Platform/`, Terraform y CI que se tocan.
2. **Decisiones** con su porqué, empezando por las pendientes de `spec.md` → Límites.
3. **Excepciones al stack** (regla de 00-01), si se agrega un paquete o un servicio.
4. **Guardarraíles.**
5. **Validación:** pruebas y medición en AWS.
6. **Secuencia de implementación.**

## Trazas distribuidas (SCRUM-131, 30-Nov-2026)

- **Componentes:** `Platform/Observability/Tracing.cs` (`AddMusubiTracing`, `MusubiSampler`, `TracingOptions`); `infra/stack/user-data.sh.tftpl` (colector ADOT en la red `musubi`); `infra/stack/iam.tf` (statement `Trazas`).
- **Decisiones:**
  - OpenTelemetry y no el SDK de X-Ray: es el estándar, el mismo código sirve para otro destino y ASP.NET Core ya crea las `Activity`.
  - Colector local (ADOT) y no exportar directo a X-Ray: la API no firma con SigV4 ni conoce AWS; si el colector cae, la API sigue (el exportador descarta).
  - Muestreo del 10 % por `TraceId` (`TraceIdRatioBasedSampler`): X-Ray cobra por traza y los spans de una petición se guardan juntos. `/health` no se traza.
  - El `traceId` del `problem+json` (el `TraceIdentifier`) va en la etiqueta `musubi.request_id`: la queja de un error lleva a su traza sin cambiar el contrato.
  - Apagado por defecto: en local y en las pruebas no sale nada.
- **Excepción al stack (regla de 00-01):**
  - Paquetes: `OpenTelemetry.Extensions.Hosting`, `OpenTelemetry.Instrumentation.AspNetCore`, `OpenTelemetry.Instrumentation.Http` y `OpenTelemetry.Exporter.OpenTelemetryProtocol` 1.21.0 (las pruebas exportan a una lista con `LockedListExporter`, sin paquete extra). Servicio: AWS X-Ray con el colector ADOT `v0.51.0`.
  - Licencia: Apache 2.0 (OpenTelemetry .NET y ADOT).
  - Mantenimiento: proyecto de la CNCF con versiones cada mes (1.21.0 del 11-Nov-2026); ADOT lo publica AWS (v0.51.0 del 29-Oct-2026).
  - Seguridad: sin avisos en NuGetAudit ni en GitHub Advisories al agregarlos; Package Source Mapping `OpenTelemetry` y `OpenTelemetry.*` verificado con caché vacía.
  - Alternativa descartada: el SDK de X-Ray para .NET (`AWSXRayRecorder`), en mantenimiento y atado a AWS.
  - Riesgo: un span de más por petición muestreada y un contenedor de ~50 MB por instancia (tope de 128 MB).
  - Plan de remoción: quitar `AddMusubiTracing` de `Program.cs`, los paquetes y el contenedor `otel` de `user-data`.
- **Validación:** `UnitTest/Platform/TracingTests.cs` (muestreo) e `IntegrationTest/Platform/TracingFlowTests.cs` (span con la ruta, `musubi.request_id`, sin `/health`, apagado no exporta). En AWS (verificado el 30-Nov-2026 con infra `0.3.11`: 12 trazas de 80 peticiones): después de `infra-up`, `aws xray get-trace-summaries --time-range-type Event` muestra las trazas de `musubi-api`. Sin `--time-range-type Event` sale vacío: por omisión X-Ray filtra por la hora que lleva el ID de la traza, y los ID de W3C no la llevan. Desde infra `0.3.12` el colector indexa `musubi.request_id` y `http.route` como anotaciones (verificado el 30-Nov-2026: el `traceId` de un 404 real encontró su traza con `--filter-expression 'annotation[musubi.request_id] = "<traceId>"'`).
