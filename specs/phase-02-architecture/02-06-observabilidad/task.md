# 02-06 — Observabilidad (tareas)

## T1 — Logs estructurados
- **Estado:** ✅ Hecho (03-Nov-2026). JSON, `TraceId` y una línea por petición sin datos personales. `RequestLoggingTests`.

## T2 — Alarmas y dashboard
- **Estado:** ✅ Hecho en Terraform (`observability.tf`, infra `0.3.4`). Falta `infra-up` y confirmar el correo de SNS.

## T3 — Seguridad en el pipeline
- **Estado:** ✅ Trivy (imagen e IaC), ZAP en el CI (`dast.yml`, SCRUM-123) y SonarCloud (job `sonarcloud` de `ci-pr.yml`, SCRUM-131).

## T4 — Métricas propias (EMF)
- **Estado:** ⏳ Por hacer (`NOTE (02-06)`).
