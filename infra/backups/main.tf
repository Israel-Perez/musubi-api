# Respaldos de la base (RNF-16, SCRUM-131). Atlas M0 no incluye respaldos: el workflow backup-db hace un mongodump
# diario, comprueba que se restaura y lo guarda aqui. Raiz de Terraform aparte (estado backups/terraform.tfstate):
# infra-down no la toca, asi los respaldos sobreviven a apagar la infraestructura. El mismo workflow la aplica.

terraform {
  required_version = ">= 1.10"

  required_providers {
    aws = {
      source  = "hashicorp/aws"
      version = "~> 6.70"
    }
  }

  # Configuracion parcial: bucket/key/region llegan con -backend-config (backup-db.yml).
  backend "s3" {}
}

provider "aws" {
  region = var.region

  default_tags {
    tags = {
      Project   = "musubi"
      ManagedBy = "terraform"
      Stack     = "backups"
    }
  }
}

variable "region" {
  description = "Region de AWS (la misma que el resto de la infraestructura)."
  type        = string
  default     = "us-east-1"
}

variable "retention_days" {
  description = "Dias que se conserva cada respaldo."
  type        = number
  default     = 30
}

data "aws_caller_identity" "current" {}

# Trivy AWS-0089: sin logs de acceso al bucket (otro bucket y su costo); solo entra el rol de despliegue.
#trivy:ignore:AWS-0089
resource "aws_s3_bucket" "backups" {
  bucket = "musubi-backups-${data.aws_caller_identity.current.account_id}"
}

resource "aws_s3_bucket_public_access_block" "backups" {
  bucket                  = aws_s3_bucket.backups.id
  block_public_acls       = true
  block_public_policy     = true
  ignore_public_acls      = true
  restrict_public_buckets = true
}

# Versionado: un respaldo sobrescrito o borrado por error se puede recuperar hasta que vence.
resource "aws_s3_bucket_versioning" "backups" {
  bucket = aws_s3_bucket.backups.id

  versioning_configuration {
    status = "Enabled"
  }
}

# Trivy AWS-0132: cifrado con la llave de S3 (AES256). Una llave KMS propia cuesta ~1 USD al mes (como media).
#trivy:ignore:AWS-0132
resource "aws_s3_bucket_server_side_encryption_configuration" "backups" {
  bucket = aws_s3_bucket.backups.id

  rule {
    apply_server_side_encryption_by_default {
      sse_algorithm = "AES256"
    }
  }
}

# Cada respaldo vive retention_days; las versiones anteriores, un dia mas.
resource "aws_s3_bucket_lifecycle_configuration" "backups" {
  bucket     = aws_s3_bucket.backups.id
  depends_on = [aws_s3_bucket_versioning.backups]

  rule {
    id     = "vencer"
    status = "Enabled"

    filter {}

    expiration {
      days = var.retention_days
    }

    noncurrent_version_expiration {
      noncurrent_days = 1
    }

    abort_incomplete_multipart_upload {
      days_after_initiation = 1
    }
  }
}

# Solo por HTTPS.
data "aws_iam_policy_document" "backups" {
  statement {
    sid     = "SoloTLS"
    effect  = "Deny"
    actions = ["s3:*"]
    resources = [
      aws_s3_bucket.backups.arn,
      "${aws_s3_bucket.backups.arn}/*",
    ]

    principals {
      type        = "*"
      identifiers = ["*"]
    }

    condition {
      test     = "Bool"
      variable = "aws:SecureTransport"
      values   = ["false"]
    }
  }
}

resource "aws_s3_bucket_policy" "backups" {
  bucket     = aws_s3_bucket.backups.id
  policy     = data.aws_iam_policy_document.backups.json
  depends_on = [aws_s3_bucket_public_access_block.backups]
}

output "bucket" {
  description = "Bucket de los respaldos (mongo/AAAA-MM-DD.archive.gz)."
  value       = aws_s3_bucket.backups.bucket
}
