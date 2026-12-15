using Amazon.Lambda.Core;
using Microsoft.AspNetCore.Identity.Data;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using ScanPay.DataModel.Model;
using ScanPay.Organization.Model;
using ScanPay.Payment.Model;
using ScanPay.Subscription.Model;
using ScanPay.SubscriptionService;
using ScanPay.Utility.Model;
using ScanPay.Wallet.Model;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using static ScanPay.Utility.Model.ResponseStatusException;

// Assembly attribute to enable the Lambda function's JSON input to be converted into a .NET class.
[assembly: LambdaSerializer(typeof(Amazon.Lambda.Serialization.Json.JsonSerializer))]

namespace ScanPay.Lambda.SetCustomSubscription
{
    public class SetCustomSubscriptionRequest: LambdaRequest
    {
        [JsonProperty("organization_id")]
        public string OrganizationID { get; set; } = DefaultValue.EMPTY_STRING;

        [JsonProperty("billing_cycle")]
        public string BillingCycle { get; set; } = RecurringFrequency.FrequencyToString(RecurringFrequency.Frequency.Monthly);

        [JsonProperty("subscription")]
        public DataModel.Model.Subscription Subscription { get; set; } = null;

        [JsonProperty("start_date")]
        public DateTime StartDate { get; set; } = DateTime.UtcNow.Date;

        [JsonProperty("end_date")]
        public DateTime? EndDate { get; set; } = null;
    }

    public class Function : BaseLambdaClient
    {
        private const string OperationName = "SetCustomSubscription::FunctionHandler";

        public async Task<object> FunctionHandler(JObject request, ILambdaContext context)
        {
            return await ProxyExecApiAsync<SetCustomSubscriptionRequest, object>(
                context: context,
                operation: OperationName,
                request: request,
                action: async normalizedRequest =>
                {
                    if (FormatValue.EmptyValue(normalizedRequest.OrganizationID))
                    {
                        throw ResponseStatusFactory.BadRequest($"OrganizationID is required. ");
                    }

                    OrganizationDb dbOrganization = await DbCRUD<OrganizationDb>.ReadAsync(normalizedRequest.OrganizationID, context);
                    if (FormatValue.IsNull(dbOrganization))
                    {
                        throw ResponseStatusFactory.NotFound($"Organization with ID {normalizedRequest.OrganizationID} not found.");
                    }

                    DataModel.Model.Subscription subscription = normalizedRequest.Subscription;
                    if (FormatValue.NotNull(subscription))
                    {
                        // update the organization channel fees
                        await DbCRUD<OrganizationDb>.UpdateAsync(normalizedRequest.OrganizationID, context, put: () => new OrganizationDb
                        {
                            CustomSubscription = subscription,
                            LastUpdate = DefaultValue.UtcNow()
                        });

                        MemcachedStore.Delete(
                            MemcachedStore.GetCacheKey(MemcachedStore.ORGANIZATION_PROFILE_FORMAT_KEY, normalizedRequest.OrganizationID), context);

                        // need to update the account subscriptioninfo as well
                        // Get subscriptionInfo from account
                        AccountDb accountDb = await DbCRUD<AccountDb>.ReadAsync(dbOrganization.AccountID, context);
                        if (FormatValue.IsNull(accountDb))
                        {
                            throw ResponseStatusFactory.NotFound($"Account with ID {dbOrganization.AccountID} not found.");
                        }

                        SubscriptionInfo subscriptionInfo = accountDb.SubscriptionInfo;
                        if (FormatValue.NotNull(subscriptionInfo))
                        {
                            string billingID = "";
                            if (FormatValue.NotEmptyValue(subscriptionInfo.BillingID))
                            {
                                // no price for the custom subscription and there is a billing id -> suspend the scheduled payment
                                SchedulePayment existingSchedulePayment = await PaymentOperation.GetSchedulePaymentAsync(normalizedRequest.OrganizationID, subscriptionInfo.BillingID, context);
                                if (FormatValue.NotNull(existingSchedulePayment) && FormatValue.NotNull(subscription.Prices))
                                {
                                    // create a new schedule payment with existing info
                                    SchedulePayment newSchedulePayment = new SchedulePayment
                                    {
                                        Amount = subscription.Prices.ContainsKey(normalizedRequest.BillingCycle) ? subscription.Prices[normalizedRequest.BillingCycle] : 0,
                                        Frequency = normalizedRequest.BillingCycle,
                                        StartDate = DefaultValue.UtcNow().Date,
                                        EndDate = existingSchedulePayment.EndDate,
                                        Description = $"Custom Subscription for {dbOrganization.Name} - {normalizedRequest.BillingCycle}",
                                        PayeeAccountID = existingSchedulePayment.PayeeAccountID,
                                        PayeeAccountName = existingSchedulePayment.PayeeAccountName,
                                        PayerAccountID = existingSchedulePayment.PayerAccountID,
                                        DonorContactID = existingSchedulePayment.DonorContactID,
                                        TargetSourceID = existingSchedulePayment.TargetSourceID,
                                        TargetSourceName = existingSchedulePayment.TargetSourceName,
                                        TargetSourceType = existingSchedulePayment.TargetSourceType,
                                        PaymentSourceType = existingSchedulePayment.PaymentSourceType,
                                        PaymentSourceID = existingSchedulePayment.PaymentSourceID,
                                        PaymentSourceName = existingSchedulePayment.PaymentSourceName,
                                        EmailLink = existingSchedulePayment.EmailLink,
                                        PayerCoverAmount = existingSchedulePayment.PayerCoverAmount,
                                        TipAmount = existingSchedulePayment.TipAmount,
                                        Processor = existingSchedulePayment.Processor,
                                        StatusState = existingSchedulePayment.StatusState,
                                        AppName = existingSchedulePayment.AppName,
                                        Runway = existingSchedulePayment.Runway,
                                        ScheduleType = existingSchedulePayment.ScheduleType,
                                        Campaign = existingSchedulePayment.Campaign,
                                        DueDate = existingSchedulePayment.DueDate,
                                    };

                                    // create the new schedule payment
                                    billingID = await PaymentOperation.CreateSchedulePaymentAsync(normalizedRequest.OrganizationID, accountDb.Email, newSchedulePayment, context);

                                    Logger.LogLine($"Payment::ScanPay.Lambda.SetCustomSubscriptionRequest::FunctionHandler - Created new schedule payment with billingID {billingID} for organization {normalizedRequest.OrganizationID}", context);

                                    // cancel the old one
                                    await PaymentOperation.CancelSchedulePaymentAsync(subscriptionInfo.BillingID, existingSchedulePayment.ScheduleType, context);
                                }
                            }
                            else
                            {
                                //!TODO: For now, assume we are reseting create an existing billing id - otherwise we need payment source info
                                if (FormatValue.NotNull(subscription.Prices))
                                {
                                    GetWalletContent walletContent = new GetWalletContent()
                                    {
                                        GetChargeCards = true,
                                    };

                                    MyWallet wallet = await WalletOperation.GetWalletAsync(dbOrganization.AccountID, walletContent, context);
                                    if (FormatValue.IsNull(wallet))
                                    {
                                        throw ResponseStatusFactory.BadRequest($"No wallet found for the organization.  Can not create a subscription payment.");
                                    }

                                    WalletPaymentSource paymentSource = wallet.DefaultPaymentSource;
                                    if (FormatValue.IsNull(paymentSource) || FormatValue.EmptyValue(paymentSource.PaymentSourceID))
                                    {
                                        throw ResponseStatusFactory.NotFound($"No default payment source found for account {dbOrganization.AccountID}. Cannot create subscription.");
                                    }

                                    SchedulePayment newSchedulePayment = new SchedulePayment
                                    {
                                        Amount = subscription.Prices.ContainsKey(normalizedRequest.BillingCycle) ? subscription.Prices[normalizedRequest.BillingCycle] : 0,
                                        Frequency = normalizedRequest.BillingCycle,
                                        StartDate = normalizedRequest.StartDate,
                                        EndDate = normalizedRequest.EndDate,
                                        Description = $"Custom Subscription for {dbOrganization.Name} - {normalizedRequest.BillingCycle}",
                                        PayeeAccountID = dbOrganization.AccountID,
                                        PayeeAccountName = dbOrganization.Name,
                                        PayerAccountID = dbOrganization.AccountID,
                                        PayerCoverAmount = 0,
                                        TipAmount = 0,
                                        Processor = accountDb.Processor,
                                        StatusState = StatusStateType.StatusToString(StatusStateType.Type.Scheduled),
                                        Runway = dbOrganization.Runway,
                                        ScheduleType = SchedulePaymentType.TypeToString(SchedulePaymentType.Type.Subscription),
                                        Campaign = DefaultValue.EMPTY_STRING,
                                        DueDate = DefaultValue.UtcNow().Date.AddDays(1), // first payment will be due tomorrow
                                        PaymentSourceType = paymentSource.PaymentSourceType,
                                        PaymentSourceID = paymentSource.PaymentSourceID,
                                        PaymentSourceName = paymentSource.PaymentSourceName,
                                        TargetSourceType = TransactionType.TypeToString(TransactionType.Type.Subscription),
                                        TargetSourceID = dbOrganization.AccountID,
                                        TargetSourceName = dbOrganization.Name,
                                    };

                                    // create the new schedule payment
                                    billingID = await PaymentOperation.CreateSchedulePaymentAsync(normalizedRequest.OrganizationID, accountDb.Email, newSchedulePayment, context);
                                }
                            }

                            // Update subscriptionInfo with the custom subscription
                            subscriptionInfo.Subscription = SubscriptionType.TypeToString(SubscriptionType.Type.Custom);
                            subscriptionInfo.BillingID = billingID;
                            await DbCRUD<AccountDb>.UpdateAsync(normalizedRequest.OrganizationID, context, put: () => new AccountDb
                            {
                                SubscriptionInfo = subscriptionInfo,
                                LastUpdate = DefaultValue.UtcNow()
                            });
                        }
                    }
                    return LambdaResponseFactory.Success<LambdaResponse>();
                },
                correlationID: GetCorrelationID(request, context),
                serviceName: "SubscriptionAPI",
                dataFactory: () => new Dictionary<string, string>
                {
                    ["component"] = "SetCustomSubscription",
                    ["lambda_request_id"] = context?.AwsRequestId ?? "",
                    ["operation"] = OperationName,
                });
        }
    }
}
