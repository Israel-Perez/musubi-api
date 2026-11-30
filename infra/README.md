# infra — Terraform de MUSUBI en AWS (spec 02-05)

| Carpeta | Qué crea | Cuándo se aplica |
|---|---|---|
| `backups/` | Bucket de los respaldos de la base (RNF-16): privado, cifrado, 30 días. Estado aparte (`backups/terraform.tfstate`): `infra-down` no lo borra | Lo aplica el workflow `backup-db` en cada corrida |
| `bootstrap/` | ECR `musubi-api`, proveedor OIDC de GitHub, rol `musubi-github-deploy`, presupuesto con alertas | **Una vez**, desde la PC de un administrador |
| `stack/` | Red (2 zonas), ALB, Auto Scaling Group (2 EC2 que crecen por CPU hasta 4, SCRUM-127), CloudFront, S3 de imágenes, IAM de las instancias, CloudWatch | Workflow `infra-up` (y `infra-down` para eliminar) |

`VERSION` es la versión de la infraestructura (tag `infra-vX.Y.Z`, `docs/versionado.md`).

## Primera vez (administrador)

```powershell
aws login                                    # usuario IAM con MFA (no Identity Center: el plan gratuito perdería los créditos)
./scripts/bootstrap-state.ps1                # bucket musubi-tfstate-<cuenta>
cd infra/bootstrap
terraform init -backend-config="bucket=musubi-tfstate-<cuenta>" -backend-config="key=bootstrap/terraform.tfstate" -backend-config="region=us-east-1" -backend-config="use_lockfile=true"
terraform apply -var "alert_email=<correo para alertas>"
```

Después, en GitHub (entorno `produccion`, solo rama `main`): variable `AWS_DEPLOY_ROLE_ARN` = salida `github_deploy_role_arn`.

## Secretos (Parameter Store, nunca en el repo)

Cada parámetro `/musubi/prod/A/B` llega a la API como la variable `A__B` (= `A:B` en .NET).

**Dos reglas que no se ven hasta que algo deja de funcionar (SCRUM-96, 11-Nov-2026):**

- **Región `us-east-1`**, la de la infra. El CLI usa la región por defecto del perfil, que puede ser otra: pasa siempre `--region us-east-1`. Un parámetro en otra región no llega a la API y no da error.
- **Una sola línea.** `user-data` escribe un `api.env` con una variable por línea, así que un valor con saltos de línea llega cortado en la primera línea. Un JSON (la llave de Firebase) se guarda compacto.

Al arrancar, la API deja en CloudWatch si el push está activo (`Push por FCM activo (proyecto …, llave …)`) o por qué está apagado (`Push apagado (MissingKey|UnreadableKey|IncompleteKey)`).

| Parámetro | Tipo | Qué es |
|---|---|---|
| `/musubi/prod/ConnectionStrings/Mongo` | SecureString | Cadena `mongodb+srv://` de Atlas |
| `/musubi/prod/Jwt/SigningKey` | SecureString | Llave HS256 (base64, 64 bytes) |
| `/musubi/prod/Email/From` | String | Remitente verificado en SES |
| `/musubi/prod/Firebase/ServiceAccount` | SecureString | JSON de la cuenta de servicio de Firebase (HU-31), **compacto en una línea**. Sin él, o cortado, el push queda apagado y los avisos solo quedan en el historial |
| `/musubi/prod/Gemini/ApiKey` | SecureString | Llave de la IA del acuerdo (HU-32/33/34) y de las ideas para vender (HU-37) |
| `/musubi/prod/Payments/EncryptionKey` | SecureString | Llave AES-256 (base64 de 32 bytes) que cifra la CLABE de la cuenta para recibir pagos (HU-55). Se genera una vez y **no se cambia**: con otra llave las cuentas guardadas ya no se leen y hay que registrarlas de nuevo. Sin ella, solo se paga en efectivo |
| `/musubi/prod/Cache/ConnectionString` | SecureString | Redis Cloud gratuito (02-02 y HU-20): caché compartida y backplane del chat en tiempo real. Formato de StackExchange.Redis: `host:puerto,user=default,password=...,abortConnect=false` (+ `,ssl=true` con TLS). **No** el comando `redis-cli -u redis://...` que muestra Redis Cloud. El puerto debe coincidir con la variable `redis_port` de Terraform (salida del grupo de seguridad). Sin el parámetro, cada instancia usa su memoria y el chat solo entrega en tiempo real dentro de su instancia |

Para guardar un secreto sin que quede en el historial de la terminal:

```powershell
$s = Read-Host "Valor" -AsSecureString
aws ssm put-parameter --region us-east-1 --name "/musubi/prod/<Clave>" --type SecureString --overwrite --value ([Net.NetworkCredential]::new('', $s).Password)
```

Para la llave de Firebase (un archivo JSON de varias líneas), compáctala y súbela desde un archivo temporal. Así no pasa por la terminal ni por las comillas de PowerShell 5.1:

```powershell
$json = [IO.File]::ReadAllText("C:\ruta\llave-firebase.json") | ConvertFrom-Json | ConvertTo-Json -Compress -Depth 5
$tmp = Join-Path $env:TEMP "fb-una-linea.json"
[IO.File]::WriteAllText($tmp, $json)
aws ssm put-parameter --region us-east-1 --name "/musubi/prod/Firebase/ServiceAccount" --type SecureString --overwrite --value "file://$tmp"
Remove-Item $tmp
```

Después de cambiar un secreto hay que reemplazar las instancias: correr `infra-up` otra vez, o iniciar un *instance refresh* del grupo `musubi-api`.

## Moderación (02-07)

Cada foto subida pasa por Rekognition (`DetectModerationLabels`). Cada texto pasa por el léxico local de la API, sin costo. **El plan gratuito de AWS no incluye Translate ni Comprehend** (responden `SubscriptionRequiredException`).

Desde la API `0.5.0-alpha.50` (SCRUM-127), el texto público (publicaciones, solicitudes, ofertas y reseñas) pasa además por Gemini, en la capa gratuita y con la misma llave `/musubi/prod/Gemini/ApiKey`. Lo configura `appsettings.Production.json` (`Moderation:TextProvider = Gemini`), así que no hay parámetro nuevo. El chat sigue solo con el léxico.

Si la cuenta pasa al plan de pago, `/musubi/prod/Moderation/TextProvider = Aws` cambia Gemini por Translate (español → inglés) y Comprehend (`DetectToxicContent`, que solo acepta inglés) después del léxico, para todo el texto. El rol de las instancias ya tiene los tres permisos (`Moderar` en `stack/iam.tf`).

Costo del piloto: ~0.50 USD/mes con 500 fotos (solo Rekognition). Precios de us-east-1:
- Rekognition: 0.001 USD por imagen;
- Translate: 15 USD por millón de caracteres;
- Comprehend: 0.0001 USD por unidad de 100 caracteres.

## Observabilidad (02-06)

- **Logs:** el contenedor escribe JSON a la consola y el driver `awslogs` los manda a `/musubi/prod/api`. Cada línea lleva `TraceId`, el mismo que recibe la app en el `problem+json` de un error.
- **Dashboard** `musubi-api` (CloudWatch → Dashboards): peticiones, 5xx, latencia p50/p95, instancias sanas, errores de la API y los últimos errores con su `TraceId`.
- **Alarmas** (aviso por correo a `alert_email`, por defecto `contacto@musubiapp.com.mx`):
  - 5 o más errores en 5 minutos;
  - 5 o más respuestas 5xx en 5 minutos;
  - menos instancias sanas que `instance_count` durante 10 minutos;
  - latencia p95 mayor a 1.5 s durante 15 minutos.
- **Confirmar el correo:** después del primer `infra-up` con 02-06, AWS manda un correo "AWS Notification - Subscription Confirmation". Hay que abrirlo y confirmar; si no, las alarmas no avisan.
- **Costo:** dentro de la capa gratuita (10 alarmas, 3 dashboards y 1,000 correos de SNS al mes).

## Dominio (`musubiapp.com.mx`, DNS en Cloudflare)

| Nombre | Para qué | Dónde se configura |
|---|---|---|
| `musubiapp.com.mx` y `www` | Sitio público con avisos legales (`musubi-landing`); `www` redirige a la raíz | Cloudflare Workers (dominios personalizados) |
| `api.musubiapp.com.mx` | La API (`API_BASE_URL` de la app). Es fija aunque se recree la infraestructura | CNAME en Cloudflare → salida `cloudfront_domain`, **DNS only** (nube gris) |
| `origin.musubiapp.com.mx` | El balanceador, solo para CloudFront por HTTPS (SCRUM-131: TLS de punta a punta, sin listener HTTP; el grupo de seguridad solo deja entrar a CloudFront y sin la cabecera secreta responde 403) | CNAME en Cloudflare → salida `alb_dns_name`, **DNS only** (nube gris); certificado ACM propio (`origin_domain`) |
| `contacto@musubiapp.com.mx` | Contacto del aviso de privacidad y de Google Play | Cloudflare Email Routing → reenvío a un buzón del equipo |
| `<token>._domainkey` (3), MX y TXT de `mail`, TXT `_dmarc` | Correo de SES con DKIM, SPF y DMARC | DNS de Cloudflare |

**Certificado de la API.** Se pide **una vez**, fuera de Terraform, porque su validación es un registro en Cloudflare. ACM lo renueva solo mientras el CNAME de validación exista. Terraform lo busca por nombre y tipo de llave (`data.aws_acm_certificate`, `key_types = ["EC_prime256v1"]`), y el apply falla si no está emitido:

```powershell
aws acm request-certificate --region us-east-1 --domain-name api.musubiapp.com.mx --validation-method DNS --key-algorithm EC_prime256v1
aws acm describe-certificate --region us-east-1 --certificate-arn <arn> --query "Certificate.DomainValidationOptions[0].ResourceRecord"
# Ese CNAME va en Cloudflare (DNS only). Espera a que el estado sea ISSUED antes de correr infra-up.
```

**Certificado del origen (SCRUM-131).** Igual que el de la API, pero para `origin.musubiapp.com.mx` (`--domain-name origin.musubiapp.com.mx`). Su CNAME de validación queda en Cloudflare para la renovación.

**Si se recrea la distribución** (`infra-down` + `infra-up`), actualiza el CNAME de `api` en Cloudflare con la nueva salida `cloudfront_domain`, y el de `origin` con la nueva `alb_dns_name` en cuanto termine: el balanceador nuevo tiene otro nombre y, hasta cambiarlo, CloudFront no llega al origen. La app no cambia.

## Correo (SES)

- **Remitente:** `Musubi <no-reply@musubiapp.com.mx>`, en `/musubi/prod/Email/From`. El dominio está verificado con DKIM y MAIL FROM `mail.musubiapp.com.mx`. Cambiar el remitente requiere reemplazar las instancias:

  ```powershell
  aws autoscaling start-instance-refresh --auto-scaling-group-name <asg> --preferences '{"MinHealthyPercentage":50,"InstanceWarmup":180}'
  ```

- **Sandbox:** mientras AWS no apruebe el acceso de producción, SES solo envía a direcciones verificadas. Para agregar un correo de prueba (le llega un enlace de confirmación):

  ```powershell
  aws sesv2 create-email-identity --email-identity "<correo>"
  ```

## Costo estimado (us-east-1, encendido 24/7)

| Recurso | USD/mes |
|---|---|
| ALB (horas + LCU mínimas) | ~18 |
| 2 × `t3.micro` (créditos `unlimited`; sin cargo extra si el promedio de CPU queda bajo el 10 %) | ~15 |
| IPv4 públicas (2 instancias + ALB) | ~15 |
| 2 discos gp3 de 10 GB | ~2 |
| CloudFront, S3, CloudWatch, Parameter Store, ECR | ~0–1 (capas gratuitas) |
| AWS WAF en CloudFront (web ACL + 4 reglas + 0.60 USD por millón de peticiones; SCRUM-131) | ~9 |
| **Total** | **~59** |

Con 100 USD de créditos conviene encenderlo solo en las ventanas de prueba y evaluación, y apagarlo con `infra-down`. Al volver a crear la infraestructura cambia la URL de CloudFront: hay que actualizar el CNAME de `api` en Cloudflare (sección "Dominio").
