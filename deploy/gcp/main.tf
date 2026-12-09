# A gcp supervisor in Google Cloud (feature 0051 R20; ADR-0069 to ADR-0071): its service account and roles on the
# group's project, the VPC cogito and its one SSH rule, its own region's router and NAT, its settings and connection key
# in Secret Manager, and one Cloud Run worker pool running the gcp image. Deployed by Infrastructure Manager (README.md);
# plain Terraform runs it too.

terraform {
  required_version = ">= 1.5"

  required_providers {
    google = {
      source  = "hashicorp/google"
      version = ">= 6.40"
    }
  }
}

provider "google" {
  project = var.project
  region  = var.region
}

locals {
  name    = "cogito-supervisor"
  network = "cogito"

  apis = [
    "artifactregistry.googleapis.com",
    "cloudresourcemanager.googleapis.com",
    "compute.googleapis.com",
    "iam.googleapis.com",
    "oslogin.googleapis.com",
    "run.googleapis.com",
    "secretmanager.googleapis.com",
  ]

  # ADR-0069: what it may do in its project, and nowhere else
  roles = [
    "roles/browser",                  # the project's number (its location, ADR-0065)
    "roles/compute.instanceAdmin.v1", # its VMs, their disks and host keys
    "roles/compute.networkAdmin",     # each region's router and NAT (ADR-0070)
    "roles/compute.osAdminLogin",     # root on its VMs through OS Login (ADR-0068)
    "roles/secretmanager.admin",      # its store and its harnesses' keys
  ]
}

resource "google_project_service" "apis" {
  for_each           = toset(local.apis)
  service            = each.value
  disable_on_destroy = false
}

# The supervisor's identity: no key is made for it; Cloud Run gives it to the worker pool.
resource "google_service_account" "supervisor" {
  account_id   = local.name
  display_name = "Cogito supervisor"
  description  = "The gcp supervisor: makes, reaches and removes the group's harness VMs (feature 0051)."
  depends_on   = [google_project_service.apis]
}

resource "google_project_iam_member" "supervisor" {
  for_each = toset(local.roles)
  project  = var.project
  role     = each.value
  member   = google_service_account.supervisor.member
}

# OS Login logs in as the service account on its own behalf.
resource "google_service_account_iam_member" "supervisor_uses_itself" {
  service_account_id = google_service_account.supervisor.name
  role               = "roles/iam.serviceAccountUser"
  member             = google_service_account.supervisor.member
}

# ADR-0070: the VPC, in auto mode, a subnet in every region named as it is; port 22 from the supervisor alone.
resource "google_compute_network" "cogito" {
  name                    = local.network
  auto_create_subnetworks = true
  description             = "cogito: the harnesses' VMs and their supervisor (ADR-0070)"
  depends_on              = [google_project_service.apis]
}

resource "google_compute_firewall" "ssh" {
  name        = "cogito-ssh"
  network     = google_compute_network.cogito.id
  description = "cogito: SSH to the harnesses' VMs from their supervisor alone (ADR-0068, ADR-0071)"
  direction   = "INGRESS"
  source_tags = ["cogito-supervisor"]
  target_tags = ["cogito-harness"]

  allow {
    protocol = "tcp"
    ports    = ["22"]
  }
}

# Its own region's router and NAT, named as the supervisor names the ones it makes in other regions, so it finds them.
resource "google_compute_router" "cogito" {
  name        = "${local.network}-${var.region}"
  region      = var.region
  network     = google_compute_network.cogito.id
  description = "cogito: the outbound route of the region's harness VMs and supervisor (ADR-0070)"
}

resource "google_compute_router_nat" "cogito" {
  name                               = "${local.network}-${var.region}"
  router                             = google_compute_router.cogito.name
  region                             = var.region
  nat_ip_allocate_option             = "AUTO_ONLY"
  source_subnetwork_ip_ranges_to_nat = "ALL_SUBNETWORKS_ALL_IP_RANGES"
}

# Cloud Run pulls from Artifact Registry and Docker Hub alone: ghcr.io through a remote repository.
resource "google_artifact_registry_repository" "ghcr" {
  location      = var.region
  repository_id = "ghcr"
  description   = "cogito: ghcr.io, where the supervisor's image is published"
  format        = "DOCKER"
  mode          = "REMOTE_REPOSITORY"

  remote_repository_config {
    docker_repository {
      custom_repository {
        uri = "https://ghcr.io"
      }
    }
  }

  depends_on = [google_project_service.apis]
}

# ADR-0071: its settings, mounted as /settings/appsettings.json; and the connection key, which enrols it once.
resource "google_secret_manager_secret" "settings" {
  secret_id = "${local.name}-settings"
  labels    = { cogito-supervisor = "settings" }

  replication {
    auto {}
  }

  depends_on = [google_project_service.apis]
}

resource "google_secret_manager_secret_version" "settings" {
  secret      = google_secret_manager_secret.settings.id
  secret_data = file("${path.module}/${var.settings_file}")
}

resource "google_secret_manager_secret" "connection_key" {
  secret_id = "${local.name}-connection-key"
  labels    = { cogito-supervisor = "connection-key" }

  replication {
    auto {}
  }

  depends_on = [google_project_service.apis]
}

resource "google_secret_manager_secret_version" "connection_key" {
  secret      = google_secret_manager_secret.connection_key.id
  secret_data = var.connection_key
}

# ADR-0071: one instance, always, in the VPC with the tag the SSH rule admits; its log is Cloud Logging's.
resource "google_cloud_run_v2_worker_pool" "supervisor" {
  name                = local.name
  location            = var.region
  deletion_protection = false
  launch_stage        = "GA"

  scaling {
    scaling_mode          = "MANUAL"
    manual_instance_count = 1
  }

  template {
    service_account = google_service_account.supervisor.email

    vpc_access {
      egress = "ALL_TRAFFIC"

      network_interfaces {
        network    = google_compute_network.cogito.name
        subnetwork = local.network
        tags       = ["cogito-supervisor"]
      }
    }

    containers {
      image = "${var.region}-docker.pkg.dev/${var.project}/${google_artifact_registry_repository.ghcr.repository_id}/${var.image}:${var.supervisor_version}"

      resources {
        limits = { cpu = "1", memory = "512Mi" }
      }

      env {
        name  = "Gcp__Project"
        value = var.project
      }

      env {
        name  = "Store"
        value = "secretmanager"
      }

      env {
        name  = "StoreUri"
        value = "https://secretmanager.googleapis.com/"
      }

      env {
        name  = "StoreName"
        value = var.store_name
      }

      # what it is called, sent once at enrolment (ADR-0067)
      env {
        name  = "Connection__Name"
        value = var.supervisor_name != "" ? var.supervisor_name : var.store_name
      }

      env {
        name = "Connection__InitialKey"
        value_source {
          secret_key_ref {
            secret  = google_secret_manager_secret.connection_key.secret_id
            version = "latest"
          }
        }
      }

      volume_mounts {
        name       = "settings"
        mount_path = "/settings"
      }
    }

    volumes {
      name = "settings"
      secret {
        secret = google_secret_manager_secret.settings.secret_id
        items {
          version = "latest"
          path    = "appsettings.json"
        }
      }
    }
  }

  depends_on = [
    google_project_iam_member.supervisor,
    google_secret_manager_secret_version.settings,
    google_secret_manager_secret_version.connection_key,
    google_compute_router_nat.cogito,
    google_compute_firewall.ssh,
  ]
}

output "service_account" {
  value = google_service_account.supervisor.email
}

output "worker_pool" {
  value = google_cloud_run_v2_worker_pool.supervisor.name
}
