# SCRUM-131 (fase 2): los recursos del TLS hasta el ALB dejaron de tener count. Estos bloques mueven el estado
# sin destruir ni recrear el listener, la regla ni el grupo (recrearlos cortaria la API).
moved {
  from = aws_lb_listener.https[0]
  to   = aws_lb_listener.https
}

moved {
  from = aws_lb_listener_rule.from_cloudfront_https[0]
  to   = aws_lb_listener_rule.from_cloudfront_https
}

moved {
  from = aws_security_group.alb_https[0]
  to   = aws_security_group.alb_https
}

moved {
  from = aws_vpc_security_group_ingress_rule.alb_https_from_cloudfront[0]
  to   = aws_vpc_security_group_ingress_rule.alb_https_from_cloudfront
}
