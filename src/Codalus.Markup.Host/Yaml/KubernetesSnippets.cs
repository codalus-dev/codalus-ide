namespace Codalus.Markup.Host.Yaml;

/// <summary>New manifests (M79b): a snippet for each kind a .NET app's deployment usually needs, offered in an empty document.</summary>
internal static class KubernetesSnippets
{
    public static readonly (string Label, string Body)[] All =
    [
        ("Deployment", """
            apiVersion: apps/v1
            kind: Deployment
            metadata:
              name: ${1:web}
              labels:
                app: ${1:web}
            spec:
              replicas: ${2:1}
              selector:
                matchLabels:
                  app: ${1:web}
              template:
                metadata:
                  labels:
                    app: ${1:web}
                spec:
                  containers:
                    - name: ${1:web}
                      image: ${3:mcr.microsoft.com/dotnet/samples:aspnetapp}
                      ports:
                        - containerPort: ${4:8080}
                      resources:
                        requests:
                          cpu: 100m
                          memory: 128Mi
                        limits:
                          memory: 256Mi
            $0
            """),
        ("Service", """
            apiVersion: v1
            kind: Service
            metadata:
              name: ${1:web}
            spec:
              type: ${2|ClusterIP,NodePort,LoadBalancer|}
              selector:
                app: ${1:web}
              ports:
                - port: ${3:80}
                  targetPort: ${4:8080}
                  protocol: TCP
            $0
            """),
        ("Ingress", """
            apiVersion: networking.k8s.io/v1
            kind: Ingress
            metadata:
              name: ${1:web}
            spec:
              rules:
                - host: ${2:web.example.com}
                  http:
                    paths:
                      - path: /
                        pathType: Prefix
                        backend:
                          service:
                            name: ${1:web}
                            port:
                              number: ${3:80}
            $0
            """),
        ("ConfigMap", """
            apiVersion: v1
            kind: ConfigMap
            metadata:
              name: ${1:web-config}
            data:
              ${2:key}: ${3:value}
            $0
            """),
        ("Secret", """
            apiVersion: v1
            kind: Secret
            metadata:
              name: ${1:web-secret}
            type: Opaque
            stringData:
              ${2:key}: ${3:value}
            $0
            """),
        ("StatefulSet", """
            apiVersion: apps/v1
            kind: StatefulSet
            metadata:
              name: ${1:db}
            spec:
              serviceName: ${1:db}
              replicas: ${2:1}
              selector:
                matchLabels:
                  app: ${1:db}
              template:
                metadata:
                  labels:
                    app: ${1:db}
                spec:
                  containers:
                    - name: ${1:db}
                      image: ${3:postgres:17}
                      volumeMounts:
                        - name: data
                          mountPath: ${4:/var/lib/postgresql/data}
              volumeClaimTemplates:
                - metadata:
                    name: data
                  spec:
                    accessModes: [ReadWriteOnce]
                    resources:
                      requests:
                        storage: ${5:1Gi}
            $0
            """),
        ("Job", """
            apiVersion: batch/v1
            kind: Job
            metadata:
              name: ${1:migrate}
            spec:
              backoffLimit: ${2:3}
              template:
                spec:
                  restartPolicy: Never
                  containers:
                    - name: ${1:migrate}
                      image: ${3:image}
            $0
            """),
        ("CronJob", """
            apiVersion: batch/v1
            kind: CronJob
            metadata:
              name: ${1:cleanup}
            spec:
              schedule: "${2:0 3 * * *}"
              jobTemplate:
                spec:
                  template:
                    spec:
                      restartPolicy: OnFailure
                      containers:
                        - name: ${1:cleanup}
                          image: ${3:image}
            $0
            """),
        ("PersistentVolumeClaim", """
            apiVersion: v1
            kind: PersistentVolumeClaim
            metadata:
              name: ${1:data}
            spec:
              accessModes:
                - ${2|ReadWriteOnce,ReadOnlyMany,ReadWriteMany|}
              resources:
                requests:
                  storage: ${3:1Gi}
            $0
            """),
        ("HorizontalPodAutoscaler", """
            apiVersion: autoscaling/v2
            kind: HorizontalPodAutoscaler
            metadata:
              name: ${1:web}
            spec:
              scaleTargetRef:
                apiVersion: apps/v1
                kind: Deployment
                name: ${1:web}
              minReplicas: ${2:1}
              maxReplicas: ${3:5}
              metrics:
                - type: Resource
                  resource:
                    name: cpu
                    target:
                      type: Utilization
                      averageUtilization: ${4:70}
            $0
            """),
        ("Namespace", """
            apiVersion: v1
            kind: Namespace
            metadata:
              name: ${1:shop}
            $0
            """),
        ("ServiceAccount", """
            apiVersion: v1
            kind: ServiceAccount
            metadata:
              name: ${1:web}
            $0
            """),
    ];
}
