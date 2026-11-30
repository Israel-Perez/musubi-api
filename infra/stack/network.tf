# Red minima y sin NAT Gateway (~32 USD/mes): las instancias salen a internet con IP publica,
# pero solo aceptan trafico del balanceador.

data "aws_availability_zones" "available" {
  state = "available"
}

locals {
  azs = slice(data.aws_availability_zones.available.names, 0, 2)
}

resource "aws_vpc" "main" {
  cidr_block           = "10.20.0.0/16"
  enable_dns_hostnames = true
  enable_dns_support   = true

  tags = { Name = "musubi" }
}

resource "aws_internet_gateway" "main" {
  vpc_id = aws_vpc.main.id
  tags   = { Name = "musubi" }
}

# IP publica en lugar de NAT Gateway (~32 USD/mes); el grupo de seguridad solo acepta al ALB.
# Trivy AWS-0164: misma razon (SCRUM-125).
#trivy:ignore:AWS-0164
resource "aws_subnet" "public" { # nosemgrep: terraform.aws.security.aws-subnet-has-public-ip-address.aws-subnet-has-public-ip-address
  count                   = length(local.azs)
  vpc_id                  = aws_vpc.main.id
  cidr_block              = cidrsubnet(aws_vpc.main.cidr_block, 8, count.index + 1)
  availability_zone       = local.azs[count.index]
  map_public_ip_on_launch = true

  tags = { Name = "musubi-publica-${local.azs[count.index]}" }
}

resource "aws_route_table" "public" {
  vpc_id = aws_vpc.main.id

  route {
    cidr_block = "0.0.0.0/0"
    gateway_id = aws_internet_gateway.main.id
  }

  tags = { Name = "musubi-publica" }
}

resource "aws_route_table_association" "public" {
  count          = length(aws_subnet.public)
  subnet_id      = aws_subnet.public[count.index].id
  route_table_id = aws_route_table.public.id
}

# Solo los servidores de CloudFront que hablan con origenes pueden llegar al balanceador.
data "aws_ec2_managed_prefix_list" "cloudfront" {
  name = "com.amazonaws.global.cloudfront.origin-facing"
}

resource "aws_security_group" "alb" {
  name        = "musubi-alb"
  description = "Balanceador: HTTP solo desde CloudFront"
  vpc_id      = aws_vpc.main.id
}

resource "aws_vpc_security_group_ingress_rule" "alb_from_cloudfront" {
  security_group_id = aws_security_group.alb.id
  description       = "CloudFront (origin-facing)"
  ip_protocol       = "tcp"
  from_port         = 80
  to_port           = 80
  prefix_list_id    = data.aws_ec2_managed_prefix_list.cloudfront.id
}

# SCRUM-131: la lista de CloudFront pesa ~55 reglas (su MaxEntries) contra el tope de 60 por grupo de seguridad,
# asi que no cabe dos veces en el mismo grupo. El 443 va en un grupo propio, tambien del balanceador.
resource "aws_security_group" "alb_https" {
  count       = var.origin_domain == "" ? 0 : 1
  name        = "musubi-alb-https"
  description = "Balanceador: HTTPS solo desde CloudFront"
  vpc_id      = aws_vpc.main.id
}

resource "aws_vpc_security_group_ingress_rule" "alb_https_from_cloudfront" {
  count             = var.origin_domain == "" ? 0 : 1
  security_group_id = aws_security_group.alb_https[0].id
  description       = "CloudFront (origin-facing) por HTTPS"
  ip_protocol       = "tcp"
  from_port         = 443
  to_port           = 443
  prefix_list_id    = data.aws_ec2_managed_prefix_list.cloudfront.id
}

resource "aws_vpc_security_group_egress_rule" "alb_to_api" {
  security_group_id            = aws_security_group.alb.id
  description                  = "Hacia la API"
  ip_protocol                  = "tcp"
  from_port                    = 8080
  to_port                      = 8080
  referenced_security_group_id = aws_security_group.api.id
}

resource "aws_security_group" "api" {
  name        = "musubi-api"
  description = "Instancias de la API: entrada solo desde el balanceador"
  vpc_id      = aws_vpc.main.id
}

resource "aws_vpc_security_group_ingress_rule" "api_from_alb" {
  security_group_id            = aws_security_group.api.id
  description                  = "Balanceador"
  ip_protocol                  = "tcp"
  from_port                    = 8080
  to_port                      = 8080
  referenced_security_group_id = aws_security_group.alb.id
}

# Salida: Atlas, SES, ECR, SSM y CloudWatch (todo por HTTPS) y el resolvedor DNS de la VPC.
# Trivy AWS-0104: sin NAT Gateway ni endpoints de VPC (costo cero), y Atlas y Redis Cloud no tienen IP fija; la entrada sigue cerrada (SCRUM-125).
#trivy:ignore:AWS-0104
resource "aws_vpc_security_group_egress_rule" "api_https" {
  security_group_id = aws_security_group.api.id
  description       = "HTTPS (servicios de AWS y Atlas)"
  ip_protocol       = "tcp"
  from_port         = 443
  to_port           = 443
  cidr_ipv4         = "0.0.0.0/0"
}

# Trivy AWS-0104: sin NAT Gateway ni endpoints de VPC (costo cero), y Atlas y Redis Cloud no tienen IP fija; la entrada sigue cerrada (SCRUM-125).
#trivy:ignore:AWS-0104
resource "aws_vpc_security_group_egress_rule" "api_mongo" {
  security_group_id = aws_security_group.api.id
  description       = "MongoDB Atlas (TLS)"
  ip_protocol       = "tcp"
  from_port         = 27017
  to_port           = 27017
  cidr_ipv4         = "0.0.0.0/0"
}

# HU-20 / 02-02: Redis Cloud (cache compartida y backplane de SignalR). Sin esta salida la conexion
# se queda en "UnableToConnect (0-read, 0-sent)" y cada instancia cae a su memoria.
# Trivy AWS-0104: sin NAT Gateway ni endpoints de VPC (costo cero), y Atlas y Redis Cloud no tienen IP fija; la entrada sigue cerrada (SCRUM-125).
#trivy:ignore:AWS-0104
resource "aws_vpc_security_group_egress_rule" "api_redis" {
  security_group_id = aws_security_group.api.id
  description       = "Redis Cloud (cache y backplane de SignalR)"
  ip_protocol       = "tcp"
  from_port         = var.redis_port
  to_port           = var.redis_port
  cidr_ipv4         = "0.0.0.0/0"
}

# Trivy AWS-0104: sin NAT Gateway ni endpoints de VPC (costo cero), y Atlas y Redis Cloud no tienen IP fija; la entrada sigue cerrada (SCRUM-125).
#trivy:ignore:AWS-0104
resource "aws_vpc_security_group_egress_rule" "api_http" {
  security_group_id = aws_security_group.api.id
  description       = "HTTP (repositorios de paquetes de Amazon Linux)"
  ip_protocol       = "tcp"
  from_port         = 80
  to_port           = 80
  cidr_ipv4         = "0.0.0.0/0"
}
