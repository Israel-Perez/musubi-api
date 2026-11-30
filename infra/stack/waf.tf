# AWS WAF delante de CloudFront (SCRUM-131, OWASP API4/API8): filtra en el borde, antes de llegar al balanceador.
# Scope CLOUDFRONT: vive en us-east-1 (la region del stack). Las metricas de cada regla van a CloudWatch sin costo.
# Costo: ~5 USD/mes la web ACL + 1 USD por regla (4) + 0.60 USD por millon de peticiones (infra/README.md).
#
# - Tope por IP: un flood de una sola IP se corta aqui. Es alto a proposito: en el campus muchos telefonos salen
#   por la misma IP (NAT de la red de la universidad); los topes finos (por persona y por ruta) siguen en la API.
# - Lista de reputacion de IPs de AWS (bots, escaneres y origenes de DDoS conocidos).
# - Reglas comunes de AWS (OWASP Top 10: XSS, LFI/RFI, SSRF a metadatos, agentes de escaneres...).
#   SizeRestrictions_BODY solo cuenta: las fotos (multipart, hasta 10 MB) pasan de los 8 KB que permite.
# - Entradas maliciosas conocidas (Log4Shell, explotacion de Java y patrones de exploits).
resource "aws_wafv2_web_acl" "edge" {
  name        = "musubi-edge"
  description = "Filtro en el borde de api.musubiapp.com.mx"
  scope       = "CLOUDFRONT"

  default_action {
    allow {}
  }

  rule {
    name     = "rate-per-ip"
    priority = 0

    action {
      block {
        custom_response {
          response_code = 429
        }
      }
    }

    statement {
      rate_based_statement {
        limit                 = var.waf_rate_limit_per_5min
        aggregate_key_type    = "IP"
        evaluation_window_sec = 300
      }
    }

    visibility_config {
      cloudwatch_metrics_enabled = true
      metric_name                = "musubi-rate-per-ip"
      sampled_requests_enabled   = true
    }
  }

  rule {
    name     = "aws-ip-reputation"
    priority = 1

    override_action {
      none {}
    }

    statement {
      managed_rule_group_statement {
        vendor_name = "AWS"
        name        = "AWSManagedRulesAmazonIpReputationList"
      }
    }

    visibility_config {
      cloudwatch_metrics_enabled = true
      metric_name                = "musubi-ip-reputation"
      sampled_requests_enabled   = true
    }
  }

  rule {
    name     = "aws-common"
    priority = 2

    override_action {
      none {}
    }

    statement {
      managed_rule_group_statement {
        vendor_name = "AWS"
        name        = "AWSManagedRulesCommonRuleSet"

        rule_action_override {
          name = "SizeRestrictions_BODY"

          action_to_use {
            count {}
          }
        }
      }
    }

    visibility_config {
      cloudwatch_metrics_enabled = true
      metric_name                = "musubi-common"
      sampled_requests_enabled   = true
    }
  }

  rule {
    name     = "aws-known-bad-inputs"
    priority = 3

    override_action {
      none {}
    }

    statement {
      managed_rule_group_statement {
        vendor_name = "AWS"
        name        = "AWSManagedRulesKnownBadInputsRuleSet"
      }
    }

    visibility_config {
      cloudwatch_metrics_enabled = true
      metric_name                = "musubi-known-bad-inputs"
      sampled_requests_enabled   = true
    }
  }

  visibility_config {
    cloudwatch_metrics_enabled = true
    metric_name                = "musubi-edge"
    sampled_requests_enabled   = true
  }
}
